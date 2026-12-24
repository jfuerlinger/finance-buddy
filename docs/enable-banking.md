# Konto über Enable Banking verknüpfen

Diese Anleitung führt vom Test mit erfundenen Daten bis zum ersten echten Konto bei der N26.

> **Niemals ins Repository oder in einen Chat:** privater Schlüssel (`.pem`), Application ID, IBAN, Kontodaten.
> Alles davon liegt in `~/.finance-buddy/`, also außerhalb des Repositorys.

## 1. Mit der Demobank ausprobieren

Voraussetzung ist das .NET 11 SDK. Einmalig dem lokalen Zertifikat vertrauen, dann starten:

```shell
dotnet dev-certs https --trust
dotnet run --project src/FinanceBuddy.AppHost
```

Danach <https://localhost:7443/connect?bank=Demobank&country=AT> öffnen. Die Demobank gibt sofort frei, und der erste Abruf läuft.

| Adresse | Zweck |
| --- | --- |
| `GET /banks?country=DE` | Banken, die Enable Banking in diesem Land kennt |
| `GET /connect?bank=…&country=…` | Freigabe bei der Bank starten |
| `GET /callback` | Rückleitung der Bank, ruft danach sofort ab |
| `POST /sync` | Alle Konten abrufen, auch als „Jetzt abrufen“ im Aspire-Dashboard |
| `GET /accounts` | Konten mit Saldo und Ablauf der Freigabe |
| `GET /accounts/{id}/transactions` | Gespeicherte Umsätze |

Die Demobank nutzt `demo.db`, echte Daten kommen in `finance-buddy.db`.

## 2. Anwendung bei Enable Banking anlegen

1. Auf [enablebanking.com](https://enablebanking.com/) anmelden, das Control Panel öffnen ([Beschreibung](https://enablebanking.com/docs/api/control-panel/)) und eine neue Anwendung anlegen.
2. Als Umgebung **Production** wählen, nicht Sandbox.
3. Den Schlüssel im Browser erzeugen lassen. Der private Schlüssel landet als `<Application ID>.pem` im Download-Ordner und wird nicht übertragen.
4. Als Redirect URL `https://localhost:7443/callback` eintragen. Production verlangt HTTPS.
5. Name, Beschreibung, Kontakt für Datenschutz sowie Adressen für Datenschutzerklärung und Nutzungsbedingungen ausfüllen und registrieren.
6. Den Schlüssel verschieben und schützen:

```shell
mkdir -p -m 700 ~/.finance-buddy
mv ~/Downloads/<Application ID>.pem ~/.finance-buddy/private-key.pem
chmod 600 ~/.finance-buddy/private-key.pem
```

## 3. Eigenes Konto freischalten (Restricted Mode)

1. Die neue Anwendung steht auf „Inactive“. Dort **Activate by linking accounts** wählen.
2. N26 auswählen, die Nutzungsbedingungen annehmen und den Zugriff in der N26-App bestätigen.
3. Jedes Konto verknüpfen, das abgerufen werden soll. Nicht verknüpfte Konten liefert die API nicht.

Diese Freischaltung ersetzt die Freigabe in Schritt 4 nicht. Beide sind nötig.

## 4. Finance Buddy verbinden

```shell
dotnet user-secrets set "EnableBanking:UseDemoBank" "false" --project src/FinanceBuddy.AppHost
dotnet user-secrets set "Parameters:enable-banking-application-id" "<Application ID>" --project src/FinanceBuddy.AppHost
dotnet run --project src/FinanceBuddy.AppHost
```

1. Unter <https://localhost:7443/banks?country=DE> und <https://localhost:7443/banks?country=AT> nachsehen, wo die N26 geführt wird.
2. <https://localhost:7443/connect?bank=N26&country=DE> öffnen, bei Bedarf mit `country=AT`, und in der N26-App bestätigen.
3. Nach der Rückleitung läuft der erste Abruf sofort. Schlägt er fehl, gleich „Jetzt abrufen“ wählen.

## Grenzen

| Thema | Enable Banking allgemein | N26 |
| --- | --- | --- |
| Dauer der Freigabe | meist 180 Tage, danach `/connect` erneut öffnen | bis zu 180 Tage |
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
Historie `/connect` erneut öffnen und bei der Bank bestätigen. Vorhandene Umsätze werden dabei ergänzt, nicht verdoppelt.

## Noch offen

- Ob Enable Banking `localhost` als Redirect URL annimmt und ob die N26 unter DE oder AT geführt wird, zeigt sich erst im Control Panel und in `/banks`.
- Der Dienst hat keine eigene Anmeldung. Bis er hinter Cloudflare Access läuft, darf er nur auf `localhost` erreichbar sein. Für den späteren Betrieb lässt sich die Rückleitung über `EnableBanking:RedirectUrl` ändern.

## Quellen

[Verknüpfte Konten](https://enablebanking.com/docs/api/linked-accounts/),
[FAQ](https://enablebanking.com/docs/faq/),
[API-Referenz](https://enablebanking.com/docs/api/reference/),
[Control Panel](https://enablebanking.com/docs/api/control-panel/),
[N26 PSD2-Dokumentation](https://github.com/n26/psd2-tpp-docs), gelesen am 24.12.2026.
