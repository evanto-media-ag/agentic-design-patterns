#!/usr/bin/env dotnet
#:package Microsoft.Agents.AI@1.29.0
#:package Microsoft.Agents.AI.Workflows@1.29.0
#:package Microsoft.Extensions.AI.OpenAI@11.1.0
#:property PublishAot=false
#:property NoWarn=$(NoWarn);OPENAI001

// Workflow oder Agent? Dieselben Kundenanfragen, zwei Bauweisen
//
//   dotnet run 01-workflow-oder-agent.cs          beide Anfragen, simuliertes Modell
//
// Echtes Modell über einen OpenAI-kompatiblen Endpunkt:
//   MODELL_NAME, MODELL_SCHLUESSEL und optional MODELL_ENDPUNKT setzen.

using System.ClientModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenAI;

const Int32 MAX_MODEL_CALLS = 8;

(String Title, String Text)[] requests =
[
	("Standardfall", "Die Jacke aus Bestellung 4711 passt nicht, ich möchte sie zurückgeben."),
	("Sonderfall",   "In Bestellung 4712 war eine Hose statt der Jacke. Ich brauche die Jacke aber bis Samstag, den 09.01.2027. Was nun?")
];

var modelName = Environment.GetEnvironmentVariable("MODELL_NAME");
Console.WriteLine(String.IsNullOrEmpty(modelName) ? "### Simuliertes Modell" : $"### Echtes Modell: {modelName}");

foreach (var (title, text) in requests)
{	// jede Anfrage einmal durch den Workflow und einmal durch den Agenten
	Console.WriteLine($"\n{title}: {text}");
	await RunAsync("Workflow", text, AnswerWithWorkflowAsync);
	await RunAsync("Agent", text, AnswerWithAgentAsync);
}

async Task RunAsync(String name, String request, Func<IChatClient, String, Task<String>> answer)
{	// zählt die Modellaufrufe und zeigt den Weg
	Shop.Path.Clear();
	var client = new CountingChatClient(CreateClient(), MAX_MODEL_CALLS);
	var result = await answer(client, request);

	Console.WriteLine($"\n  {name}, Modellaufrufe: {client.Calls}");
	Console.WriteLine($"    Weg:      {String.Join(" -> ", Shop.Path)}");
	Console.WriteLine($"    Ergebnis: {result.ReplaceLineEndings(" ")}");
}

IChatClient CreateClient()
{	// ohne MODELL_NAME antwortet das simulierte Modell
	if (String.IsNullOrEmpty(modelName))
	{
		return new SimulatedChatClient();
	}

	var key      = Environment.GetEnvironmentVariable("MODELL_SCHLUESSEL") ?? throw new InvalidOperationException("MODELL_SCHLUESSEL fehlt.");
	var endpoint = Environment.GetEnvironmentVariable("MODELL_ENDPUNKT");
	if (String.IsNullOrEmpty(endpoint))
	{	// OpenAI direkt: neuere Modelle erlauben Werkzeuge nur über die Responses-Schnittstelle ohne Einschränkung
		return new OpenAIClient(new ApiKeyCredential(key)).GetResponsesClient().AsIChatClient(modelName);
	}

	// andere Anbieter: Chat Completions ist der gemeinsame Nenner
	var options = new OpenAIClientOptions { Endpoint = new Uri(endpoint) };

	return new OpenAIClient(new ApiKeyCredential(key), options).GetChatClient(modelName).AsIChatClient();
}

// ---- Bauweise 1: Workflow. Der Code bestimmt den nächsten Schritt ------------------------------

static async Task<String> AnswerWithWorkflowAsync(IChatClient client, String request)
{
	var read   = new ReadExecutor(client);
	var check  = new CheckExecutor();
	var answer = new AnswerExecutor(client);
	var human  = new HumanExecutor();

	var workflow = new WorkflowBuilder(read)
		.AddEdge<Case>(read, check,   c => c?.Order is not null)
		.AddEdge<Case>(read, human,   c => c?.Order is null)
		.AddEdge(check, answer)
		.WithOutputFrom(answer, human)
		.Build();

	await using var run = await InProcessExecution.RunStreamingAsync(workflow, request);
	var result = "";
	await foreach (var evt in run.WatchStreamAsync())
	{
		switch (evt)
		{
			case WorkflowOutputEvent output:
				result = $"{output.Data}";
				break;
			case WorkflowErrorEvent error:
				throw new InvalidOperationException("Der Workflow ist gescheitert.", error.Exception);
		}
	}

	return result;
}

// ---- Bauweise 2: Agent. Das Modell bestimmt den nächsten Schritt -------------------------------

static async Task<String> AnswerWithAgentAsync(IChatClient client, String request)
{
	var agent = new ChatClientAgent(client, name: "Kundenservice", instructions: $"""
		Du bearbeitest Anfragen im Kundenservice eines Onlinehändlers. Heute ist der {Shop.TODAY:dd.MM.yyyy}.
		Ermittle die nötigen Fakten mit den Werkzeugen, bevor du antwortest. Nenne nur Fakten aus Anfrage und Werkzeugen.
		Das Shopsystem weiß nur, was bestellt wurde, nicht, was im Paket lag. Glaube hier dem Kunden und gehe auf sein Anliegen ein.
		Du darfst nichts zusagen und nichts auslösen. Schlage dem Kunden eine Lösung vor, die ein Mitarbeiter freigibt.
		Antworte in höchstens drei Sätzen und sprich den Kunden mit Sie an.
		""",
		tools: [AIFunctionFactory.Create(Shop.GetOrder), AIFunctionFactory.Create(Shop.CheckReturn), AIFunctionFactory.Create(Shop.GetStock), AIFunctionFactory.Create(Shop.GetDelivery)]);

	return (await agent.RunAsync(request)).Text;
}

// ---- Schritte des Workflows --------------------------------------------------------------------

/// <summary> Was das Modell aus der Anfrage herausliest. </summary>
sealed record Reading(
	[property: Description("true nur, wenn der Kunde einen bestellten Artikel zurückgeben will und sonst nichts verlangt")] Boolean IsReturn,
	[property: Description("Bestellnummer, sonst leer")] String OrderNo);

/// <summary> Der Vorgang auf seinem Weg durch den Workflow. Ohne Order ist der Fall nicht vorgesehen. </summary>
sealed record Case(String Request, String? Order, String Facts = "");

/// <summary> Schritt 1: Das Modell liest die Anfrage. </summary>
sealed class ReadExecutor(IChatClient client) : Executor<String, Case>("Anfrage lesen")
{
	private readonly AIAgent mAgent = new ChatClientAgent(client, name: "Leser", instructions: "Du liest Anfragen im Kundenservice und entnimmst ihnen Anliegen und Bestellnummer.");

	public override async ValueTask<Case> HandleAsync(String request, IWorkflowContext context, CancellationToken ct = default)
	{
		Shop.Path.Add("Anfrage lesen");
		var reading = (await mAgent.RunAsync<Reading>(request, cancellationToken: ct)).Result;

		return new Case(request, reading.IsReturn && Shop.Knows(reading.OrderNo) ? reading.OrderNo : null);
	}
}

/// <summary> Schritt 2: Der Code prüft Bestellung und Frist. </summary>
sealed class CheckExecutor() : Executor<Case, Case>("Frist prüfen")
{
	public override ValueTask<Case> HandleAsync(Case item, IWorkflowContext context, CancellationToken ct = default) =>
		ValueTask.FromResult(item with { Facts = $"{Shop.GetOrder(item.Order!)} {Shop.CheckReturn(item.Order!)}" });
}

/// <summary> Schritt 3: Das Modell formuliert die Antwort. </summary>
sealed class AnswerExecutor(IChatClient client) : Executor<Case, String>("Antwort schreiben")
{
	private readonly AIAgent mAgent = new ChatClientAgent(client, name: "Schreiber", instructions: """
		Du schreibst Antworten im Kundenservice, höchstens drei Sätze, mit Sie. Nenne nur die angegebenen Fakten,
		immer mit dem Ende der Rückgabefrist. Erfinde keine Adressen, Portale oder Bedingungen. Versprich keine Erstattung, das Serviceteam prüft erst die Ware.
		""");

	public override async ValueTask<String> HandleAsync(Case item, IWorkflowContext context, CancellationToken ct = default)
	{
		Shop.Path.Add("Antwort schreiben");

		return (await mAgent.RunAsync($"Anfrage: {item.Request}\nFakten: {item.Facts}", cancellationToken: ct)).Text;
	}
}

/// <summary> Alles, was der Workflow nicht kennt, geht an einen Menschen. </summary>
sealed class HumanExecutor() : Executor<Case, String>("Mensch")
{
	public override ValueTask<String> HandleAsync(Case item, IWorkflowContext context, CancellationToken ct = default)
	{
		Shop.Path.Add("Mensch");

		return ValueTask.FromResult("An einen Mitarbeiter übergeben, dieser Fall ist nicht vorgesehen.");
	}
}

// ---- Shopsystem: nur lesende Funktionen --------------------------------------------------------

/// <summary> Erfundene Daten. Der Workflow ruft die Funktionen im Code auf, der Agent bekommt sie als Werkzeuge. </summary>
static class Shop
{
	public static readonly DateOnly TODAY = new(2027, 1, 4);

	private static readonly Dictionary<String, (String Item, DateOnly Delivered)> sOrders = new()
	{
		["4711"] = ("Jacke Größe M", new(2026, 12, 12)),
		["4712"] = ("Jacke Größe L", new(2026, 12, 30))
	};

	/// <summary> Protokoll der Schritte, nur für die Ausgabe. </summary>
	public static List<String> Path { get; } = [];

	public static Boolean Knows(String orderNo) => sOrders.ContainsKey(orderNo);

	[Description("Liefert den bestellten Artikel und das Zustelldatum einer Bestellung.")]
	public static String GetOrder([Description("Bestellnummer")] String orderNo)
	{
		Path.Add("Bestellung laden");

		return sOrders.TryGetValue(orderNo, out var order)
			? $"Bestellung {orderNo}: bestellt war {order.Item}, Paket zugestellt am {order.Delivered:dd.MM.yyyy}."
			: $"Bestellung {orderNo} ist unbekannt.";
	}

	[Description("Prüft, ob eine Bestellung noch zurückgegeben werden kann.")]
	public static String CheckReturn([Description("Bestellnummer")] String orderNo)
	{	// 30 Tage ab Lieferung
		Path.Add("Frist prüfen");
		if (!sOrders.TryGetValue(orderNo, out var order))
		{
			return $"Bestellung {orderNo} ist unbekannt.";
		}

		var until = order.Delivered.AddDays(30);

		return TODAY <= until ? $"Rückgabe möglich bis {until:dd.MM.yyyy}." : $"Die Rückgabefrist ist am {until:dd.MM.yyyy} abgelaufen.";
	}

	[Description("Liefert den Lagerbestand eines Artikels.")]
	public static String GetStock([Description("Artikel mit Größe, zum Beispiel: Jacke Größe L")] String item)
	{
		Path.Add("Lager prüfen");

		return item.Contains("Jacke", StringComparison.OrdinalIgnoreCase) ? $"{item}: 3 Stück auf Lager." : $"{item}: nicht auf Lager.";
	}

	[Description("Liefert die Versandarten mit dem Liefertermin bei Bestellung am heutigen Tag.")]
	public static String GetDelivery()
	{
		Path.Add("Liefertermin prüfen");

		return "Standard: 11.01.2027. Express: 06.01.2027, 9,90 Euro.";
	}
}

// ---- Zähler und Grenze für Modellaufrufe -------------------------------------------------------

/// <summary> Zählt jeden Modellaufruf und bricht ab, wenn die Grenze überschritten wird. </summary>
sealed class CountingChatClient(IChatClient inner, Int32 maxCalls) : DelegatingChatClient(inner)
{
	public Int32 Calls { get; private set; }

	public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
	{
		if (++Calls > maxCalls)
		{
			throw new InvalidOperationException($"Mehr als {maxCalls} Modellaufrufe, der Lauf wird abgebrochen.");
		}

		return base.GetResponseAsync(messages, options, cancellationToken);
	}
}

// ---- Simuliertes Modell ------------------------------------------------------------------------

/// <summary> Spielt feste Antworten und Werkzeugaufrufe ab. </summary>
sealed class SimulatedChatClient : IChatClient
{
	public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
	{
		var history   = messages.ToList();
		var isSpecial = history.Any(m => m.Text.Contains("4712"));
		var message   = options?.Instructions switch
		{
			{ } text when text.StartsWith("Du liest")      => Say(JsonSerializer.Serialize(new Reading(!isSpecial, isSpecial ? "4712" : "4711"), JsonSerializerOptions.Web)),
			{ } text when text.StartsWith("Du bearbeitest") => ActAsAgent(isSpecial, history.Count(m => m.Role == ChatRole.Tool)),
			_                                              => Say("Gern nehmen wir die Jacke zurück. Bitte senden Sie sie bis 11.01.2027 an uns. Nach Eingang prüft unser Serviceteam die Erstattung.")
		};

		return Task.FromResult(new ChatResponse(message));
	}

	private static ChatMessage ActAsAgent(Boolean isSpecial, Int32 step) => (isSpecial, step) switch
	{	// je Aufruf ein Werkzeug, am Ende die Antwort
		(false, 0) => Call("GetOrder", ("orderNo", "4711")),
		(false, 1) => Call("CheckReturn", ("orderNo", "4711")),
		(false, _) => Say("Sie können die Jacke aus Bestellung 4711 bis 11.01.2027 zurückgeben. Nach Eingang prüft unser Serviceteam die Erstattung."),
		(true, 0)  => Call("GetOrder", ("orderNo", "4712")),
		(true, 1)  => Call("GetStock", ("item", "Jacke Größe L")),
		(true, 2)  => Call("GetDelivery"),
		_          => Say("Die Jacke in Größe L ist auf Lager und wäre per Express am 06.01.2027 bei Ihnen, also rechtzeitig vor Samstag. Ich schlage vor, sie so zu versenden und die Hose zurückzunehmen. Ein Mitarbeiter prüft das und meldet sich bei Ihnen.")
	};

	private static ChatMessage Say(String text) => new(ChatRole.Assistant, text);

	private static ChatMessage Call(String tool, params (String Name, Object? Value)[] arguments) =>
		new(ChatRole.Assistant, [new FunctionCallContent(Guid.NewGuid().ToString("N"), tool, arguments.ToDictionary(a => a.Name, a => a.Value))]);

	public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
	{
		foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
		{
			yield return update;
		}
	}

	public Object? GetService(Type serviceType, Object? serviceKey = null) => null;

	public void Dispose() { }
}
