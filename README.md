# Agentic Design Patterns mit dem Microsoft Agent Framework

Kleine, lauffähige .NET-Beispiele zur Blogserie von [evanto](https://www.evanto.de). Jedes Beispiel ist eine einzelne Datei.

## Starten

Voraussetzung ist das [.NET-10-SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
cd beispiele
dotnet run 05-schleife.cs
```

Ohne weitere Angaben antwortet ein simuliertes Modell. Das kostet nichts und liefert immer dieselbe Ausgabe. Die erste Zeile der Ausgabe nennt, welches Modell geantwortet hat.

| Beispiel | Pattern | Was Sie sehen |
|---|---|---|
| [`01-workflow-oder-agent.cs`](beispiele/01-workflow-oder-agent.cs) | Workflow oder Agent | Dieselben Anfragen in beiden Bauweisen, mit Weg und Zahl der Modellaufrufe |
| [`05-schleife.cs`](beispiele/05-schleife.cs) | Evaluator-Optimizer | Erfolg, Stillstand, Rückfall und Rundenlimit |

## Echtes Modell

Die Beispiele sprechen mit jedem OpenAI-kompatiblen Endpunkt, der strukturierte Ausgaben (JSON-Schema) unterstützt. `01-workflow-oder-agent.cs` braucht außerdem Werkzeugaufrufe und nutzt bei OpenAI die Responses-Schnittstelle, die im .NET-Paket noch als experimentell markiert ist.

| Variable | Bedeutung |
|---|---|
| `MODELL_NAME` | Name des Modells, schaltet die Simulation ab |
| `MODELL_SCHLUESSEL` | API-Schlüssel |
| `MODELL_PRUEFER` | anderes Modell desselben Anbieters für die Prüfung, ohne Angabe gilt `MODELL_NAME` |
| `MODELL_ENDPUNKT` | Adresse des Dienstes, ohne Angabe gilt OpenAI |

Modelle, die ihre Denkschritte als eigenen Inhaltsteil vom Typ `thinking` zurückgeben, funktionieren nicht: Das OpenAI-Paket für .NET kann die Antwort nicht lesen, und der Lauf bricht ab. So geschehen mit `mistral-large-latest` am 1. Januar 2027. Getestet sind `gpt-6-luna` und `mistral-small-latest`.

Die Aufrufe kosten dann Geld, und das Ergebnis kann bei jedem Lauf anders ausfallen.

## Hinweis

Die Beispiele zeigen jeweils ein Pattern und sind kein Produktionscode. Personen, Firmen und Bestellungen sind erfunden.

## Quellen

Die Abbruchregeln für Stillstand und Rückfall in `05-schleife.cs` folgen der Idee aus [GEEF](https://github.com/chr0mcom/geef) von Stefan S. Bechtel. Der Code ist eigenständig geschrieben.

## Lizenz

Der Code steht unter der [MIT-Lizenz](LICENSE).
