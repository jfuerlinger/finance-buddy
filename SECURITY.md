# Umgang mit Geheimnissen und Kontodaten

Dieses Repository ist öffentlich. Was einmal gepusht wurde, gilt als bekannt, auch wenn es später gelöscht wird.

## Was nie ins Repository gehört

- der private Schlüssel der Enable-Banking-Anwendung (`.pem`)
- das Token oder die Zugangsdaten des Cloudflare Tunnels
- JWTs, Session-IDs, Passwörter und sonstige Zugangsdaten
- echte IBANs, Kontonummern, Salden, Umsätze und Depotbestände
- Konto- und Depot-Exporte (CSV, Excel, PDF, CAMT, MT940 usw.)
- Datenbanken, Protokolle und Screenshots mit echten Daten

Das gilt auch für Issues, Pull Requests, Commit-Nachrichten und Actions-Protokolle.

## Wohin stattdessen

- **Schlüssel:** außerhalb des Projektordners, in `~/.finance-buddy/`, nur für dich lesbar (`chmod 600`).
- **Konfiguration:** ebenfalls in `~/.finance-buddy/` oder in `.env`. Dort steht der Pfad zum Schlüssel, nicht der Schlüssel selbst. `.env.example` zeigt nur Variablennamen und Platzhalter.
- **Aspire, lokal:** Geheimnisse als Parameter mit `secret: true` anlegen und die Werte mit `dotnet user-secrets` im AppHost speichern, nie in `appsettings*.json`.
- **Betrieb auf Proxmox:** Schlüssel, Datenbank-Passwort und Cloudflare-Token nur auf dem Server ablegen, nicht in Compose-Dateien oder Images.
- **Kontodaten:** in der Postgres-Datenbank, lokal im Docker-Volume `finance-buddy-postgres`. Das Passwort vergibt Aspire und legt es in den User Secrets ab. Als zweites Netz ignoriert Git im Projekt den Ordner `data/`.
- **Testdaten:** immer erfunden. CSV- und CAMT-Dateien nimmt Git nur aus einem Ordner `fixtures/synthetic/` an. Erfundene IBANs bekommen die Prüfziffer `00`, die es bei echten nie gibt (zum Beispiel `AT00 1234 5678 9012 3456`). Wo die Prüfziffer stimmen muss, `AT61 1904 3002 3457 3201` oder `DE89 3704 0044 0532 0130 00` verwenden.

## Prüfung einrichten (einmal pro Klon)

[gitleaks](https://github.com/gitleaks/gitleaks) installieren, unter macOS mit:

```sh
brew install gitleaks
```

Dann im Projektordner den Hook aktivieren:

```sh
git config core.hooksPath .githooks
```

Ab dann bricht jeder Commit ab, der eine gesperrte Datei, einen Schlüssel, ein Token oder eine IBAN enthält. GitHub Actions wiederholt die Prüfung bei jedem Pull Request. Diese zweite Prüfung läuft erst **nach** dem Push, ersetzt den Hook also nicht.

Beträge, Namen und Screenshots erkennt keine der beiden Prüfungen. Vor dem Commit deshalb `git diff --staged` ansehen.

Bei einem Fehlalarm die Ausnahme so eng wie möglich in `.gitleaks.toml` oder `.gitignore` eintragen, nicht mit `--no-verify` umgehen.

## Wenn doch etwas gepusht wurde

1. Den Schlüssel oder das Token sofort sperren und ersetzen. Beim Cloudflare-Token „Rotate token“ mit „Also disconnect existing replicas“ wählen. Löschen im Repository genügt nicht.
2. Bei Kontodaten das Repository auf privat stellen, dann die Git-Historie bereinigen.
3. Erst danach weiterarbeiten.
