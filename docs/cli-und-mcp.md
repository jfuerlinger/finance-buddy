# CLI und MCP-Server

Alle Funktionen der API gibt es auf drei Wegen. Alle entstehen aus derselben Liste in `src/FinanceBuddy.Tools/Operations.cs`. Ein Test schlägt fehl, sobald dort eine Funktion der API fehlt.

| Weg | Für wen |
|---|---|
| MCP-Server im Netz, `https://<adresse>/mcp` | Agenten auf jedem Gerät und in der Cloud, ohne Installation |
| Befehle von `finance-buddy` | Menschen und Skripte |
| `finance-buddy mcp` | Agenten auf dem eigenen Gerät, die Dateien von dort importieren sollen |

Die Anmeldung läuft überall per OAuth 2: Der Browser öffnet sich, du meldest dich wie auf der Webseite an, und das Programm bekommt ein eigenes Token. Zugelassen ist nur, wer auch die Webseite öffnen darf.

## Cloudflare einmalig einrichten

Die Anmeldung übernimmt Cloudflare Access mit [Managed OAuth](https://developers.cloudflare.com/cloudflare-one/access-controls/applications/http-apps/managed-oauth/). Finance Buddy selbst prüft wie bisher nur das Token von Access.

1. **Zero Trust → Access controls → Applications** öffnen und die Anwendung bearbeiten.
2. Unter **Advanced settings** **Managed OAuth** einschalten.
3. **Allow localhost clients** und **Allow loopback clients** einschalten, für die CLI und Claude Code.
4. Unter **Allowed redirect URIs** `https://claude.ai/api/mcp/auth_callback` eintragen, für Claude im Web, in der App und in Cowork.
5. **Access token lifetime** auf 15 Minuten und **Grant session duration** auf zwei Wochen stellen. Tokens erneuern sich von selbst, nach zwei Wochen ist eine neue Anmeldung nötig.

## MCP-Server im Netz

In Claude unter **Einstellungen → Connectors** einen eigenen Connector mit der Adresse `https://<adresse>/mcp` anlegen und auf „Verbinden“ drücken.

In Claude Code hinzufügen und danach mit `/mcp` anmelden:

```shell
claude mcp add --transport http finance-buddy https://finance.example/mcp
```

Dieser Server liest keine Dateien. `import_trade_republic` erwartet hier den Inhalt der CSV-Datei als `csv`. Für lange Exporte ist der Import über die Webseite oder die CLI einfacher.

## CLI

Voraussetzung ist das .NET 11 SDK. Im Ordner des Repositorys:

```shell
dotnet pack src/FinanceBuddy.Cli -o ./dist
dotnet tool install --global FinanceBuddy.Cli --add-source ./dist
```

Für eine neue Fassung zuerst `dotnet tool uninstall --global FinanceBuddy.Cli` ausführen und dann beide Schritte wiederholen.

Die Adresse steht in der Umgebungsvariable `FINANCE_BUDDY_URL`, ohne Angabe gilt `https://localhost:7443`. Danach:

```shell
finance-buddy login
finance-buddy --help
finance-buddy portfolios
finance-buddy import-trade-republic --person Anna --file ~/Downloads/export.csv
finance-buddy save-entries --file buchungen.json
finance-buddy logout
```

`finance-buddy <befehl> --help` zeigt alle Angaben, bei Befehlen mit JSON-Datei auch deren Aufbau. Ergebnisse kommen als JSON. Rückgabewert: 0 Erfolg, 1 Fehler, 2 falsche Bedienung.

Die Tokens liegen in `~/.finance-buddy/login.json`, unter macOS und Linux nur für dich lesbar. Wer die Datei hat, kann alle Kontodaten lesen und Depotdaten ändern. `finance-buddy logout` widerruft und löscht sie.

## MCP-Server auf dem eigenen Gerät

Einmal `finance-buddy login` ausführen, dann gilt die Anmeldung auch hier. In Claude Code:

```shell
claude mcp add finance-buddy --env FINANCE_BUDDY_URL=https://finance.example -- finance-buddy mcp
```

In der Claude-Desktop-App unter `mcpServers` in `claude_desktop_config.json`. Findet die App das Programm nicht, den vollen Pfad angeben, meist `~/.dotnet/tools/finance-buddy` (ausgeschrieben, ohne `~`):

```json
{
  "mcpServers": {
    "finance-buddy": {
      "command": "finance-buddy",
      "args": ["mcp"],
      "env": { "FINANCE_BUDDY_URL": "https://finance.example" }
    }
  }
}
```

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
