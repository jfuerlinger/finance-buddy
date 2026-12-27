# CLI und MCP-Server

Das Programm `finance-buddy` bietet alle Funktionen der API, als Befehle für Menschen und als MCP-Server für Agenten. Beides entsteht aus derselben Liste in `src/FinanceBuddy.Cli/Operations.cs`. Ein Test schlägt fehl, sobald dort eine Funktion der API fehlt.

## Installieren

Voraussetzung ist das .NET 11 SDK. Im Ordner des Repositorys:

```shell
dotnet pack src/FinanceBuddy.Cli -o ./dist
dotnet tool install --global FinanceBuddy.Cli --add-source ./dist
```

Für eine neue Fassung zuerst `dotnet tool uninstall --global FinanceBuddy.Cli` ausführen und dann beide Schritte wiederholen.

## Mit dem Server verbinden

| Umgebungsvariable | Wert |
|---|---|
| `FINANCE_BUDDY_URL` | Adresse von Finance Buddy, ohne Angabe `https://localhost:7443` |
| `FINANCE_BUDDY_ACCESS_CLIENT_ID` | Client ID des Dienst-Tokens, nur hinter Cloudflare Access |
| `FINANCE_BUDDY_ACCESS_CLIENT_SECRET` | Client Secret des Dienst-Tokens |

Das Dienst-Token für den Zugang durch Cloudflare Access:

1. In Cloudflare unter **Zero Trust → Access controls → Service credentials → Service Tokens** [ein Token anlegen](https://developers.cloudflare.com/cloudflare-one/access-controls/service-credentials/service-tokens/). Das Secret wird nur einmal angezeigt.
2. Bei der Anwendung Finance Buddy eine zusätzliche Richtlinie mit der Aktion **Service Auth** anlegen, die genau dieses Token zulässt.

Wer das Token hat, kann alle Kontodaten lesen und Depotdaten ändern. Es gehört nicht ins Repository und nicht in einen Chat.

## Befehle

```shell
finance-buddy --help
finance-buddy portfolios
finance-buddy import-trade-republic --person Anna --file ~/Downloads/export.csv
finance-buddy save-entries --file buchungen.json
```

`finance-buddy <befehl> --help` zeigt alle Angaben, bei Befehlen mit JSON-Datei auch deren Aufbau. Ergebnisse kommen als JSON. Rückgabewert: 0 Erfolg, 1 Fehler, 2 falsche Bedienung.

## MCP-Server

In Claude Code:

```shell
claude mcp add finance-buddy --env FINANCE_BUDDY_URL=https://finance.example --env FINANCE_BUDDY_ACCESS_CLIENT_ID=... --env FINANCE_BUDDY_ACCESS_CLIENT_SECRET=... -- finance-buddy mcp
```

In der Claude-Desktop-App unter `mcpServers` in `claude_desktop_config.json`. Findet die App das Programm nicht, den vollen Pfad angeben, meist `~/.dotnet/tools/finance-buddy` (ausgeschrieben, ohne `~`):

```json
{
  "mcpServers": {
    "finance-buddy": {
      "command": "finance-buddy",
      "args": ["mcp"],
      "env": {
        "FINANCE_BUDDY_URL": "https://finance.example",
        "FINANCE_BUDDY_ACCESS_CLIENT_ID": "...",
        "FINANCE_BUDDY_ACCESS_CLIENT_SECRET": "..."
      }
    }
  }
}
```

Der Server läuft auf dem eigenen Gerät und spricht über die Standardein- und -ausgabe. Agenten, die in der Cloud laufen, erreichen ihn nicht.

## Depotdaten einpflegen

| Werkzeug | Zweck |
|---|---|
| `save_entries` | Käufe, Verkäufe, Dividenden, Zinsen, Gebühren, Steuern, Ein- und Ausbuchungen |
| `save_holdings` | Vollständiger Bestand an einem Tag, mit Gesamtwert je Position |
| `import_trade_republic` | CSV-Export aus der App von Trade Republic |
| `delete_entry`, `delete_portfolio` | Falsches endgültig löschen |

- **Nichts doppelt:** Jede Buchung braucht die Nummer aus dem Beleg als `reference`. Dieselbe Nummer ändert die vorhandene Buchung.
- **Alles oder nichts:** Ist eine Angabe falsch, wird nichts gespeichert, und die Meldung nennt die Stelle. Geprüft werden unter anderem Prüfziffer der ISIN, Vorzeichen und Datum.
- **Bestand und Buchungen sind getrennt.** Buchungen ändern den Bestand nicht, er kommt aus `save_holdings`.
- **Bankkonten** kommen nur über Enable Banking, damit Umsätze nicht doppelt erscheinen.

## CSV von Trade Republic

In der App: Profil → Kontoauszüge → Transaktionsexport. Die Datei lässt sich unter „Einstellungen“ → „Verbindungen“ hochladen oder mit `import-trade-republic` übernehmen.

- Zeiträume dürfen sich überschneiden.
- Kartenzahlungen, Überweisungen und andere reine Kontobewegungen werden nicht übernommen, aber gezählt.
- Eine korrigierte Dividende steht dreimal in der Datei: ursprünglich, storniert und neu. Alle drei werden gespeichert, in Summe zählt nur die neue.
- Die Datei nennt keinen aktuellen Wert. Bis ein Bestand eingetragen ist, zeigt das Depot nur Buchungen.
- Ein Kinderdepot braucht einen eigenen Namen, damit es sich nicht mit dem eigenen Depot mischt.
- Trade Republic beschreibt das Format nicht. Eine unbekannte Handelsart bricht den Import ab, statt den Bestand zu verfälschen.
