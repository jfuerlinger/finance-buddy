# Konto über Enable Banking verknüpfen

Diese Anleitung führt vom Test mit erfundenen Daten bis zum ersten echten Konto bei der N26.

> **Niemals ins Repository oder in einen Chat:** privater Schlüssel (`.pem`), Application ID, IBAN, Kontodaten.
> Schlüssel liegen in `~/.finance-buddy/`, Kontodaten in der Postgres-Datenbank, beides also außerhalb des Repositorys.

## 1. Mit der Demobank ausprobieren

Voraussetzung sind das .NET 11 SDK und Docker (oder Podman), denn Aspire startet Postgres als Container. Einmalig dem lokalen Zertifikat vertrauen, dann starten:

```shell
dotnet dev-certs https --trust
dotnet run --project src/FinanceBuddy.AppHost
```

Danach <https://localhost:7443> öffnen und unter „Einstellungen“ ein Konto verbinden: Land Österreich, Demobank, Person Anna.
Die Demobank gibt sofort frei, und der erste Abruf lädt rund ein Jahr erfundener Umsätze. Mit Ben kommt die zweite Person des
erfundenen Haushalts dazu, das Gemeinschaftskonto erscheint trotzdem nur einmal.

Die Oberfläche braucht diese Adressen nicht, sie sind für Skripte und das Aspire-Dashboard gedacht:

| Adresse | Zweck |
| --- | --- |
| `GET /banks?country=DE` | Banken, die Enable Banking in diesem Land kennt |
| `GET /people` | Eingerichtete Personen |
| `GET /connect?person=…&bank=…&country=…` | Freigabe bei der Bank starten, `person` darf bei nur einer Person fehlen |
| `GET /callback` | Rückleitung der Bank, ruft danach sofort ab und öffnet im Browser „Verbindungen“ |
| `POST /sync` | Alle Konten abrufen, auch als „Jetzt abrufen“ im Aspire-Dashboard |
| `GET /accounts` | Konten mit Personen, Saldo und Ablauf der Freigabe, mit `?person=…` gefiltert |
| `GET /accounts/{id}/transactions` | Gespeicherte Umsätze |

Die Demobank nutzt das Schema `demo`, echte Daten kommen in das Schema `haushalt`. Beides liegt im Docker-Volume
`finance-buddy-postgres` und bleibt nach dem Beenden erhalten. Wer es löscht, löscht auch die Kontodaten.

### Bisher SQLite verwendet?

Beim ersten Zugriff übernimmt Finance Buddy alle Daten aus `~/.finance-buddy/finance-buddy.db` (Demobank: `demo.db`) nach Postgres,
solange dort noch kein Konto steht. Eine neue Freigabe ist nicht nötig. Die Datei bleibt unverändert liegen. Sie enthält echte
Kontodaten und darf gelöscht werden, sobald alles stimmt.

## 2. Anwendung bei Enable Banking anlegen

Jede Person im Haushalt macht die Schritte 2 und 3 selbst, mit eigenem Zugang und nur für eigene Konten. So verlangen es die
[Nutzungsbedingungen](https://enablebanking.com/terms) im Restricted Mode. Offen ist, ob der gemeinsame Betrieb mit den Schlüsseln
mehrerer Personen erlaubt ist. Das vor dem Anschluss der zweiten Person mit Enable Banking klären.

1. Auf [enablebanking.com](https://enablebanking.com/) anmelden, das Control Panel öffnen ([Beschreibung](https://enablebanking.com/docs/api/control-panel/)) und eine neue Anwendung anlegen.
2. Als Umgebung **Production** wählen, nicht Sandbox.
3. Den Schlüssel im Browser erzeugen lassen. Der private Schlüssel landet als `<Application ID>.pem` im Download-Ordner und wird nicht übertragen.
4. Als Redirect URL `https://localhost:7443/callback` eintragen. Production verlangt HTTPS.
5. Name, Beschreibung, Kontakt für Datenschutz sowie Adressen für Datenschutzerklärung und Nutzungsbedingungen ausfüllen und registrieren.
6. Den Schlüssel verschieben und schützen:

```shell
mkdir -p -m 700 ~/.finance-buddy
mv ~/Downloads/<Application ID>.pem ~/.finance-buddy/
chmod 600 ~/.finance-buddy/<Application ID>.pem
```

## 3. Eigenes Konto freischalten (Restricted Mode)

1. Die neue Anwendung steht auf „Inactive“. Dort **Activate by linking accounts** wählen.
2. N26 auswählen, die Nutzungsbedingungen annehmen und den Zugriff in der N26-App bestätigen.
3. Jedes Konto verknüpfen, das abgerufen werden soll. Nicht verknüpfte Konten liefert die API nicht.

Diese Freischaltung ersetzt die Freigabe in Schritt 4 nicht. Beide sind nötig.

## 4. Finance Buddy verbinden

```shell
dotnet user-secrets set "EnableBanking:UseDemoBank" "false" --project src/FinanceBuddy.AppHost
dotnet user-secrets set "EnableBanking:People:0:Name" "<Name>" --project src/FinanceBuddy.AppHost
dotnet user-secrets set "EnableBanking:People:0:ApplicationId" "<Application ID>" --project src/FinanceBuddy.AppHost
dotnet run --project src/FinanceBuddy.AppHost
```

Jede weitere Person bekommt die nächste Nummer, also `EnableBanking:People:1:Name` und so weiter. Liegt ein Schlüssel woanders,
hilft `EnableBanking:People:<Nummer>:PrivateKeyPath`.

1. <https://localhost:7443/einstellungen/verbindungen> öffnen und bei „Land der Bank“ nachsehen, ob die N26 unter Deutschland oder Österreich geführt wird.
2. Bank und Person wählen, „Weiter zur Bank“ drücken und in der N26-App bestätigen.
3. Nach der Rückleitung läuft der erste Abruf sofort. Schlägt er fehl, gleich „Jetzt abrufen“ wählen.

### Bisher nur eine Person eingerichtet?

Die alte Einstellung läuft weiter, die Person heißt dann „Person 1“. Für den Haushalt so umstellen:

1. Den Schlüssel umbenennen: `mv ~/.finance-buddy/private-key.pem ~/.finance-buddy/<Application ID>.pem`
2. Sich selbst als Nummer 0 eintragen, mit derselben Application ID wie bisher. **Die Nummer 0 bekommt alle schon gespeicherten Konten.**
3. Weitere Personen ab Nummer 1 eintragen und neu starten.

Eine neue Freigabe ist dafür nicht nötig.

### Gemeinschaftskonten

Es genügt, wenn eine Person das Konto verknüpft. Verknüpfen es beide, bleibt es ein Konto mit zwei Personen, abgerufen wird über die
zuletzt erteilte Freigabe.

## Grenzen

| Thema | Enable Banking allgemein | N26 |
| --- | --- | --- |
| Dauer der Freigabe | meist 180 Tage, danach das Konto erneut verbinden | bis zu 180 Tage |
| Historie | voll oft nur etwa eine Stunde nach der Freigabe, später oft nur 90 Tage | voll nur **15 Minuten** lang, danach 90 Tage |
| Abrufe ohne anwesenden Benutzer | bei vielen Banken etwa 4 pro Tag | höchstens 4 pro Tag |
| Nachträgliche Änderungen | je nach Bank | Kartenzahlungen erscheinen zuerst als Autorisierung und werden später ersetzt |
| Spaces | | eigene Unterkonten, im Saldo des Hauptkontos nicht enthalten |

So geht Finance Buddy damit um:

- Der erste Abruf holt die längste verfügbare Historie, jeder weitere die Zeit seit dem letzten Abruf plus 30 Tage.
- Nach vier Abrufen in 24 Stunden stoppt `/sync` für dieses Konto. Der Abruf direkt nach einer Freigabe ist davon ausgenommen.
- Ersetzt die Bank eine Buchung, wird die alte ausgeblendet, aber nicht gelöscht (`removed_at`).
- Vorgemerkte Umsätze werden bei jedem Abruf durch den aktuellen Stand ersetzt.

## Details zu den Umsätzen

`GET /accounts/{id}/transactions` zeigt neben Betrag und Text auch das Konto der Gegenseite (`counterpartyAccount`), Valutadatum,
Buchungsart, Referenz und Händlerkategorie, soweit die Bank sie liefert. Kartenzahlungen haben kein Gegenkonto.

Umsätze aus einem älteren Stand von Finance Buddy werden beim nächsten Abruf ergänzt, soweit er zurückreicht. Für die volle
Historie das Konto unter „Verbindungen“ erneut verbinden und bei der Bank bestätigen. Vorhandene Umsätze werden dabei ergänzt, nicht verdoppelt.

## Noch offen

- Ob Enable Banking `localhost` als Redirect URL annimmt und ob die N26 unter DE oder AT geführt wird, zeigt sich erst im Control Panel und in `/banks`.
- In der Entwicklung hat der Dienst keine Anmeldung und darf nur auf `localhost` erreichbar sein. Im Betrieb verlangt er ein Token von Cloudflare Access (siehe [README](../README.md#betrieb)). Dort zeigt `EnableBanking:RedirectUrl` auf die öffentliche Adresse, die auch bei Enable Banking eingetragen sein muss.

## Quellen

[Verknüpfte Konten](https://enablebanking.com/docs/api/linked-accounts/),
[FAQ](https://enablebanking.com/docs/faq/),
[API-Referenz](https://enablebanking.com/docs/api/reference/),
[Control Panel](https://enablebanking.com/docs/api/control-panel/),
[N26 PSD2-Dokumentation](https://github.com/n26/psd2-tpp-docs), gelesen am 24.12.2026.
