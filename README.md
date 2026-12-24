# Finance Buddy

Private Finanzübersicht nach dem Vorbild von [Finanzfluss Copilot](https://finanzfluss.de/copilot): alle Konten, Umsätze und Depots an einem Ort, mit Vermögensverlauf und kategorisierten Ausgaben.

> **Stand: in Arbeit.** Fertig sind der Abruf über Enable Banking und die [Oberfläche](#oberfläche) für Konten und Umsätze.
> [Kategorien](#kategorien) lernt Finance Buddy aus deinen Zuordnungen. Depots und Vermögen fehlen noch. Dieses Dokument legt Umfang, Technik und Architektur fest.
>
> **[Annahme]** markiert, was noch nicht bestätigt ist. Die offenen Punkte stehen gesammelt unter [Offene Entscheidungen](#offene-entscheidungen).

> [!WARNING]
> Dieses Repository ist öffentlich. Private Schlüssel, Tokens, Kontodaten, Depot-Exporte und Datenbankdateien gehören niemals hinein, auch nicht als Testdaten.

## Umfang

| Stufe | Inhalt |
|---|---|
| **1. Konten** | Banken über Enable Banking verbinden, Salden und Umsätze täglich abrufen, Kontenliste und Umsatzliste mit Suche |
| **2. Ausgaben** | Kategorien mit selbst lernender Zuordnung, Einnahmen, Ausgaben und Sparquote je Monat |
| **3. Depots** | Bestände und Buchungen automatisch abrufen, Kurse laden, Wert und Gewinn je Position, auch für Kryptowerte |
| **4. Vermögen** | Gesamtvermögen über die Zeit, Aufteilung nach Anlageklasse, manuelle Werte wie Bargeld oder Kredite |
| **Später** | Zeitgewichtete Rendite, Dividendenübersicht, Budgets, Vergleich mit Indizes |

**Nicht vorgesehen:** Überweisungen oder Wertpapieraufträge (die Anwendung liest nur), Nutzung durch Dritte, Steuerberechnung, native Apps für iOS und Android.

**Ein Haushalt, eine Übersicht:** Finance Buddy verwaltet die Konten und Depots aller Personen im Haushalt gemeinsam. Alle zugelassenen Personen sehen dasselbe, getrennte Rechte gibt es nicht. Jedes Konto und Depot ist einer oder mehreren Personen zugeordnet, damit sich die Übersicht nach Person filtern lässt.

## Technik

Festgelegt sind C# mit .NET 11, Orchestrierung mit [Aspire](https://aspire.dev) und der Betrieb auf einem eigenen Proxmox-Host hinter Cloudflare. Der Rest der Tabelle ist die Empfehlung dazu.

| Bereich | Auswahl | Begründung |
|---|---|---|
| Sprache und Laufzeit | C# mit .NET 11 | Vorgabe. [Support bis 14.11.2028](https://dotnet.microsoft.com/en-us/platform/support/policy), gleich lang wie bei .NET 10. `decimal` rechnet Kurse und Stückzahlen ohne Rundungsfehler von Gleitkommazahlen. |
| Orchestrierung | Aspire 17 | Vorgabe. Ein AppHost startet in der Entwicklung alle Teile. Logs, Traces und Metriken sind im Aspire-Dashboard sichtbar. |
| Oberfläche | Blazor, [statisch am Server gerendert](https://learn.microsoft.com/aspnet/core/blazor/components/render-modes) | Eine Sprache für alles, keine eigene Web-API nötig. Bankdaten und Schlüssel bleiben am Server. Filter stehen in der Adresse. Es gibt keine dauerhafte Verbindung zum Browser, die bei jedem Neustart durch Watchtower abreißen würde. |
| Hintergrundabruf | `BackgroundService` in derselben Anwendung | Ein täglicher Lauf braucht keinen eigenen Dienst. |
| Datenbank | PostgreSQL 18, Zugriff mit [Npgsql](https://www.npgsql.org) | Vorgabe. Aspire startet sie in der Entwicklung als Container. Eigene Typen für Datum, Zeitpunkt und Dezimalzahlen, Sicherung im laufenden Betrieb. |
| Zugang | Cloudflare Tunnel mit Cloudflare Access | Vorgabe. Kein offener Port am Router, Anmeldung vor der Anwendung. |
| Tests | xUnit, API-Antworten aus erfundenen JSON-Dateien, Postgres über [Testcontainers](https://dotnet.testcontainers.org) | Tests laufen ohne Bankzugang, aber gegen eine echte Datenbank. Sie brauchen Docker oder in `FINANCE_BUDDY_TEST_POSTGRES` die Verbindung zu einem vorhandenen Server. |

### Oberfläche

Das Menü folgt dem [Project Buddy](https://github.com/jfuerlinger/project-buddy), Farben, Schrift und Bausteine kommen aus dem Design-System „Software Factory“. `tokens.css` und `factory.css` sind von dort übernommen und werden nicht von Hand geändert. Abweichend davon ist die Oberfläche deutsch.

| Seite | Inhalt |
|---|---|
| Übersicht | Gesamtsaldo, laufender Monat, Saldoverlauf, Einnahmen und Ausgaben je Monat, größte Ausgaben |
| Umsätze | Suche und Filter, links die Gegenseiten mit Summe, rechts die Umsätze, darunter alle Angaben zum gewählten Umsatz |
| Auswertung | Einnahmen, Ausgaben, Sparquote und Saldo je Monat, dazu Summen je Gegenseite oder Kategorie |
| Konto | Saldo, Verlauf und letzte Umsätze eines Kontos |
| Einstellungen | Konten verbinden und abrufen, Kategorien verwalten, helle oder dunkle Darstellung |

Ganz oben im Menü lässt sich die Person wählen, `Strg+K` oder `⌘K` öffnet die Suche. Für alle Auswertungen gilt:

- Umbuchungen zwischen Konten des Haushalts und vorgemerkte Umsätze zählen nicht mit. Umbuchungen erkennt Finance Buddy an der IBAN der Gegenseite.
- Der Saldoverlauf ist aus dem letzten Saldo und den Umsätzen zurückgerechnet. Er beginnt dort, wo für jedes Konto Umsätze vorliegen.
- Beträge verschiedener Währungen werden nie addiert, sondern getrennt angezeigt.

### Kategorien

Wähle bei einem Umsatz eine Kategorie, und ähnliche Umsätze übernehmen sie sofort, auch alle künftigen. Das Lernen läuft vollständig in Finance Buddy, Kontodaten gehen an keinen fremden Dienst.

- **Ähnlich** sind Umsätze derselben Richtung mit gleicher Gegenseite, gleichem Gegenkonto oder ähnlichem Namen, etwa eine andere Filiale. Wörter, die überall vorkommen, zählen wenig. Bei Zahlungsdiensten wie PayPal zählt nur der Buchungstext.
- **Korrigieren:** Unter den ähnlichsten Beispielen entscheidet die Mehrheit der letzten fünf, bei Gleichstand das neueste. Eine einzelne Ausnahme kippt also keine gefestigte Zuordnung.
- **Lieber offen als falsch:** Ohne ausreichend ähnliches Beispiel bleibt ein Umsatz ohne Kategorie. Der Filter „Ohne Kategorie“ zeigt, was noch fehlt.
- Umbuchungen im Haushalt haben keine Kategorie. Vorgemerkte Umsätze zeigen nur die gelernte, weil sie bei jedem Abruf neu entstehen.

### Projektstruktur

| Projekt | Aufgabe |
|---|---|
| `src/FinanceBuddy.AppHost` | Aspire: startet lokal alles und beschreibt den Betrieb |
| `src/FinanceBuddy.Web` | ASP.NET-Core-Anwendung: Oberfläche, Rückleitung der Bank, täglicher Abruf |
| `src/FinanceBuddy.Scraper` | Browser-Abruf für Depotanbieter ohne Schnittstelle, eigener Container (ab Stufe 3) |
| `src/FinanceBuddy.Banking` | Enable-Banking-Client, Abruflogik, Speicherung |
| `tests/FinanceBuddy.Banking.Tests` | Tests mit erfundenen Daten |

Aspire 17 verlangt für den AppHost mindestens .NET 10, das Paket [`Aspire.Hosting.AppHost`](https://www.nuget.org/packages/Aspire.Hosting.AppHost) unterstützt auch .NET 11. `Aspire.AppHost.Sdk` und `AddProject` sind [veraltet](https://devblogs.microsoft.com/aspire/whats-new-aspire-17/), neue Projekte verwenden `Microsoft.NET.Sdk` und `AddDotnetProject`.

## Architektur

Eine Hauptanwendung mit klar getrennten Modulen, dazu ein eigener Container für das Scraping. Jede Datenquelle steckt hinter einer Schnittstelle, damit ein Depotanbieter oder eine Kursquelle austauschbar bleibt.

```mermaid
flowchart LR
    Browser["Browser"] --> CF["Cloudflare Access"]
    CF --> Tunnel["cloudflared"]
    subgraph VM["Eigener Proxmox-Host (Docker Compose)"]
        Tunnel --> Proxy["Reverse Proxy"]
        Proxy --> UI["Oberfläche (Blazor)"]
        subgraph App["FinanceBuddy.Web"]
            UI --> Core["Auswertung: Kategorien, Vermögen, Rendite"]
            Job["Täglicher Abruf"] --> Bank["Kontenquelle"]
            Job --> Price["Kursquelle"]
            Job --> Depot["Depotquellen"]
        end
        Core --> DB[("PostgreSQL")]
        Bank --> DB
        Price --> DB
        Depot --> DB
        Folder["Überwachter Ordner (CSV)"] --> Depot
        Depot --> Scraper["FinanceBuddy.Scraper (Browser)"]
        App -. "Logs, Traces" .-> Dash["Aspire-Dashboard"]
    end
    Bank --> EB["Enable Banking API"]
    EB --> Banks["Banken"]
    Price --> Quotes["Anbieter für Kursdaten"]
    Depot --> Api["Schnittstellen der Depotanbieter"]
    Scraper --> Sites["Webseiten der Depotanbieter"]
```

### Konten über Enable Banking

Der [Restricted Mode](https://enablebanking.com/docs/api/linked-accounts/) ist für die individuelle, nicht kommerzielle Nutzung mit eigenen Konten gedacht. Es braucht zwei getrennte Schritte:

1. **Konto verknüpfen:** Im Control Panel eine Production-Anwendung anlegen und jedes Konto über „Activate by linking accounts“ freischalten. Nicht verknüpfte Konten liefert die API nicht.
2. **Zugriff autorisieren:** Danach startet Finance Buddy selbst die Freigabe bei der Bank.

Die Schritte im Detail beschreibt [docs/enable-banking.md](docs/enable-banking.md).

```mermaid
sequenceDiagram
    actor Nutzer
    participant FB as Finance Buddy
    participant EB as Enable Banking
    participant Bank
    Nutzer->>FB: Bank verbinden
    FB->>EB: POST /auth
    EB-->>FB: Link zur Freigabe
    FB-->>Nutzer: Weiterleitung
    Nutzer->>Bank: Zugriff freigeben
    Bank-->>EB: Bestätigung
    EB-->>Nutzer: Weiterleitung zurück mit code
    Nutzer->>FB: Callback mit code
    FB->>EB: POST /sessions
    EB-->>FB: Session und Konten
    FB->>EB: Salden und gesamte Historie
    loop täglich bis zum Ablauf
        FB->>EB: Salden und neue Umsätze
    end
```

Vorgaben aus der [FAQ](https://enablebanking.com/docs/faq) und der [API-Referenz](https://enablebanking.com/docs/api/reference/), die den Entwurf bestimmen:

| Vorgabe | Folge für Finance Buddy |
|---|---|
| Eine Freigabe gilt je nach Bank begrenzt, meist 180 Tage. | Ablaufdatum anzeigen und 14 Tage vorher erinnern. |
| Viele Banken erlauben rund 4 Hintergrundabrufe pro Tag. | Ein geplanter Abruf pro Tag. Nach `ASPSP_RATE_LIMIT_EXCEEDED` 6 Stunden warten. |
| Die volle Historie gibt es oft nur etwa eine Stunde nach der Freigabe, später meist nur 90 Tage. | Direkt nach der Freigabe alles laden. |
| Konto-IDs ändern sich mit jeder neuen Freigabe. | Konten über `identification_hash` wiedererkennen. |
| `entry_reference` ist nur innerhalb eines Kontos stabil, kann fehlen oder doppelt vorkommen. | Eindeutigkeit nur je Konto prüfen, sonst Ersatzschlüssel verwenden. |
| Vorgemerkte Umsätze haben meist keine stabile Kennung. | Vorgemerkte Umsätze bei jedem Abruf vollständig ersetzen. |
| Das JWT zur Anmeldung gilt höchstens 24 Stunden. | Kurzlebig bei Bedarf erzeugen und nicht speichern. |

#### Konten mehrerer Personen

Die [Nutzungsbedingungen](https://enablebanking.com/terms) (Stand 9. Jänner 2026, Abschnitt „Restriction of Use“) erlauben die kostenlose private Nutzung nur mit Konten, die der Person gehören, die sie im Control Panel verknüpft hat. Geschäftskonten sind ausgeschlossen. Daraus folgt:

- **Jede Person hat eine eigene Anwendung** bei Enable Banking, mit eigenem Zugang, eigener Application ID und eigenem Schlüssel. Sie verknüpft nur ihre eigenen Konten und gibt sie selbst bei ihrer Bank frei.
- **Finance Buddy verwaltet mehrere Anwendungen** und wählt je Freigabe die passende. Beim Verbinden einer Bank wird deshalb zuerst die Person gewählt.
- **Gemeinschaftskonten zählen nur einmal.** Der `identification_hash` ist laut [API-Referenz](https://enablebanking.com/docs/api/reference/) auch bei verschiedenen Personen gleich. Es genügt, wenn eine Person das Konto verbindet. Verbinden es beide, bleibt es ein Konto mit zwei Personen. Abgerufen wird nur über eine Freigabe.

Zwei Punkte lassen die Bedingungen offen. Vor dem Anschluss weiterer Personen sollten sie mit Enable Banking geklärt werden:

- **Gemeinsamer Betrieb:** Der Zugang zur API darf Dritten nicht überlassen werden. Unklar ist, ob das auch gilt, wenn Finance Buddy die Schlüssel mehrerer Haushaltsmitglieder verwendet.
- **Täglicher Abruf:** Die Bedingungen untersagen den Zugriff durch „automated devices or mechanisms“. Die [FAQ](https://enablebanking.com/docs/faq) beschreibt Hintergrundabrufe dagegen als vorgesehen.

Finance Buddy unterstützt mehrere Banken gleichzeitig, auch aus verschiedenen Ländern. Jede Bank hat eine eigene Freigabe mit eigenem Ablaufdatum. Alle österreichischen Banken arbeiten laut [Länderseite](https://enablebanking.com/docs/markets/at/) mit einer Weiterleitung zur Bank. Welche Kontoarten eine Bank tatsächlich liefert, zeigt erst der Test mit dem echten Konto.

### Depots

Enable Banking kennt [keinen Kontotyp für Wertpapierdepots](https://enablebanking.com/docs/api/reference/) (`CACC`, `CARD`, `CASH`, `LOAN`, `SVGS`, `OTHR`). Depots und Kryptowerte brauchen daher einen eigenen Weg. Das Verrechnungskonto eines Depots kann trotzdem als Bankkonto abrufbar sein, das ist je Anbieter zu prüfen.

Der Abruf läuft so weit wie möglich automatisch. Je Anbieter gilt diese Reihenfolge:

1. **Offizielle Schnittstelle** mit einem Schlüssel, der nur lesen darf.
2. **Web-Scraping** nur, wenn es keine Schnittstelle gibt und der Anbieter automatisierte Zugriffe nicht verbietet. Ein eigener Container `FinanceBuddy.Scraper` meldet sich mit einem ferngesteuerten Browser an und liest Bestände und Buchungen aus.
3. **CSV-Datei**, wenn beides ausscheidet. Die Datei wird von Hand beim Anbieter exportiert und in einem überwachten Ordner abgelegt. Finance Buddy liest sie automatisch ein.

Beim Einlesen einer CSV-Datei werden bereits bekannte Buchungen übersprungen, auch wenn sich die Zeiträume zweier Dateien überschneiden. Steht eine korrigierte Buchung zusätzlich zur ursprünglichen in der Datei, etwa bei Dividenden, zählt nur die Korrektur.

Für das Scraping gilt:

- **Zweiter Faktor:** Verlangt ein Anbieter eine Freigabe in seiner App, ist sie von Hand nötig. Manche verlangen das bei jeder Anmeldung. Der Abruf hat dafür den Zustand „wartet auf Freigabe“ und schickt eine Benachrichtigung.
- **Fehlgeschlagene Anmeldung:** Es gibt keinen automatischen zweiten Versuch, damit der Zugang nicht gesperrt wird.
- **Auslöser:** Der Abruf läuft nach Zeitplan. **[Annahme]** Wo jede Anmeldung eine Freigabe braucht, startet ihn erst eine neue Buchung am Verrechnungskonto. Das ist noch nicht getestet.
- **Fremde Programme:** Der Container kann fertige Werkzeuge ausführen, etwa zum Laden und Auslesen von PDF-Belegen. Version und Prüfsumme sind festgelegt, weil diese Programme Zugangsdaten sehen können.
- **Zugangsdaten:** Sie erlauben oft mehr als nur Lesen. Sie liegen nur auf dem Server, und der Scraper enthält keine Funktionen für Aufträge oder Überweisungen.
- **Nutzungsbedingungen:** Sie werden vor dem Bau je Anbieter geprüft. Wer automatisierte Zugriffe verbietet, wird nicht gescrapt, sondern über die CSV-Datei angebunden.
- **Ausfälle:** Ändert sich eine Webseite, bricht der Abruf ab, statt falsche Werte zu speichern. Die letzten gültigen Bestände bleiben sichtbar, mit Datum.
- **Trennung:** Der Scraper öffnet die Datenbank nicht. Er liefert seine Ergebnisse nur an `FinanceBuddy.Web`.

Kurse kommen täglich von einem Anbieter für Kursdaten, der noch auszuwählen ist.

## Datenmodell

```mermaid
erDiagram
    PERSON ||--o{ CONNECTION : erteilt
    PERSON }|--o{ ACCOUNT : besitzt
    PERSON }|--o{ PORTFOLIO : besitzt
    CONNECTION ||--o{ ACCOUNT : liefert
    CONNECTION |o--o{ FETCH_ATTEMPT : protokolliert
    ACCOUNT ||--o{ BALANCE : hat
    ACCOUNT ||--o{ TRANSACTION : enthält
    CATEGORY |o--o{ TRANSACTION : ordnet
    CATEGORY ||--o{ CATEGORY_RULE : hat
    CATEGORY |o--o{ CATEGORY : gliedert
    PORTFOLIO ||--o{ PORTFOLIO_ENTRY : enthält
    SECURITY |o--o{ PORTFOLIO_ENTRY : betrifft
    SECURITY ||--o{ PRICE : hat
    PORTFOLIO ||--o{ HOLDING : meldet
    PORTFOLIO |o--o{ FETCH_ATTEMPT : protokolliert
    SECURITY ||--o{ HOLDING : betrifft
    ACCOUNT |o--o{ NET_WORTH_ITEM : bewertet
    PORTFOLIO |o--o{ NET_WORTH_ITEM : bewertet
```

| Tabelle | Zweck | Wichtige Felder |
|---|---|---|
| `people` | Person im Haushalt | Name, Kennung der eigenen Enable-Banking-Anwendung (nicht der Schlüssel) |
| `account_owners`, `portfolio_owners` | Zuordnung zu einer oder mehreren Personen | Konto oder Depot, Person |
| `connections` | Freigabe bei einer Bank | Person, Bank, Session-ID, gültig bis, Status, letzter Abruf |
| `accounts` | Giro-, Spar-, Karten-, Kredit- oder manuelles Konto | `identification_hash` (eindeutig, leer bei manuellen Konten), aktuelle Konto-ID, Name, Art, Währung |
| `balances` | Kontostand zu einem Zeitpunkt | Konto, Datum, Saldoart, Betrag |
| `transactions` | Umsatz | Konto, `dedup_key` (eindeutig je Konto), Buchungs- und Valutadatum, Betrag mit Vorzeichen, Gegenpartei, Text, Status, `removed_at` |
| `fetch_attempts` | Protokoll der Abrufe bei Banken und Depotanbietern, schützt vor Tageslimits und wiederholten Fehlanmeldungen | Bankfreigabe oder Depot, Zeitpunkt, Auslöser, Ergebnis (auch „wartet auf Freigabe“) |
| `categories` | Kategorie | Name (eindeutig ohne Groß- und Kleinschreibung) |
| `category_decisions` | Selbst gewählte Kategorie | Umsatz, Kategorie, Zeitpunkt |
| `portfolios` | Depot | Name, Anbieter, Währung |
| `securities` | Wertpapier oder Kryptowert | Kennung (ISIN, bei Kryptowerten das Symbol), Name, Anlageklasse, Währung |
| `portfolio_entries` | Kauf, Verkauf, Dividende, Gebühr, Steuer, Ein- oder Ausbuchung | Depot, Wertpapier, Datum, Art, Stückzahl, Kurs, Betrag, Importschlüssel |
| `holdings` | Vom Anbieter gemeldeter Bestand an einem Tag | Depot, Wertpapier, Datum, Stückzahl, Wert |
| `prices` | Tageskurs | Wertpapier, Datum, Kurs, Währung, Quelle |
| `net_worth_items` | Tageswert eines Kontos oder Depots | Datum, Konto oder Depot, Wert in EUR |

**Regeln**

- **Beträge** stehen als Ganzzahl in der kleinsten Währungseinheit (bei EUR in Cent), dazu immer die Währung. Stückzahlen und Kurse haben mehr Nachkommastellen und werden als `numeric` gespeichert.
- **Zeitpunkte** stehen in UTC (`timestamptz`), Buchungstage als reines Datum (`date`).
- **Schemas:** Echte Daten liegen im Schema `haushalt`, die der Demobank im Schema `demo`.
- **Änderungen** am Datenmodell sind neue SQL-Skripte in `src/FinanceBuddy.Banking/Schema`. Die Anwendung führt fehlende Skripte beim Öffnen der Datenbank aus.
- **Wiedererkennung:** `dedup_key` ist die `entry_reference`. Fehlt sie, entsteht der Schlüssel aus Datum, Betrag, Gegenpartei, Text und einer laufenden Nummer für gleiche Umsätze am selben Tag.
- **Ersetzte Umsätze:** Manche Banken ersetzen eine Kartenautorisierung später durch die endgültige Buchung. Der alte Umsatz bekommt dann `removed_at` und zählt nicht mehr mit, bleibt aber nachvollziehbar.
- **Kategorien:** Gespeichert werden nur selbst gewählte Kategorien. Gelernte entstehen bei jedem Laden neu und überschreiben nie eine selbst gewählte.
- **Umbuchungen** zwischen Konten des Haushalts zählen, auch von einer Person zur anderen, weder als Einnahme noch als Ausgabe. Sonst wäre die Sparquote falsch.
- **Positionen** ergeben sich aus den Depotbuchungen. `holdings` dient zur Kontrolle und springt ein, wenn ein Anbieter keine vollständigen Buchungen liefert.
- **Vermögensverlauf:** `net_worth_items` lässt sich aus Salden, Buchungen und Kursen neu berechnen. An Tagen ohne Abruf gilt der letzte bekannte Wert. Kredite zählen negativ.
- **Fremdwährungen** werden zum Tageskurs in EUR umgerechnet. **[Annahme]** Die Leitwährung ist EUR.

## Betrieb

Finance Buddy läuft als Docker Compose auf einem eigenen Proxmox-Host. Zugriff gibt es nur über Cloudflare. Die Auslieferung folgt dem Muster der übrigen Dienste auf diesem Host.

**Ausrollen**

1. Lokal startet `aspire run` die Anwendung samt Dashboard.
2. Jeder Push auf `main` testet den Code, baut das Image aus dem `Dockerfile` und legt es als `:test` in der GitHub Container Registry ab. Pull Requests bauen nur zur Probe.
3. Auf dem Server prüft [Watchtower](https://watchtower.nickfedor.com/) regelmäßig auf ein neues Image und startet den Container damit neu.
4. Compose-Datei, `.env` und Schlüsseldateien liegen nur auf dem Server oder in einem privaten Repository, nicht hier.

So braucht GitHub keinen Zugang zum Heimnetz. Das Compose aus `aspire publish` wird nicht verwendet, weil Tunnel, Reverse Proxy und Watchtower auf dem Server schon laufen.

| Einstellung im Betrieb | Wert |
|---|---|
| `CloudflareAccess__TeamDomain` | `https://<team>.cloudflareaccess.com` |
| `CloudflareAccess__Audience` | AUD-Tag der Access-Anwendung |
| `EnableBanking__RedirectUrl` | öffentliche Adresse mit `/callback` |
| `EnableBanking__UseDemoBank` | `true` für erfundene Daten |
| `ConnectionStrings__financebuddy` | `Host=…;Database=financebuddy;Username=…;Password=…`, der Benutzer muss Schemas anlegen dürfen |
| `Storage__Folder` | im Image `/data`, für die Schlüsseldateien und die Übernahme einer alten SQLite-Datei |

Ohne die beiden `CloudflareAccess`-Werte startet die Anwendung nur in der Entwicklung. Die Werte je Person beschreibt [docs/enable-banking.md](docs/enable-banking.md).

**Zugang und Sicherheit**

- **Tunnel:** `cloudflared` baut die Verbindung von innen auf und leitet an den Reverse Proxy weiter. Die Anwendung veröffentlicht keinen eigenen Port.
- **Anmeldung:** Cloudflare Access lässt nur die eingetragenen E-Mail-Adressen der Haushaltsmitglieder zu. Die Anwendung prüft zusätzlich bei jeder Anfrage das Token im Header `Cf-Access-Jwt-Assertion` auf [Signatur, Aussteller, Ablauf und AUD](https://developers.cloudflare.com/cloudflare-one/access-controls/applications/http-apps/authorization-cookie/validating-json/). Ohne gültiges Token gibt es keine Daten, auch nicht im Heimnetz.
- **Rückleitung der Bank:** Sie geht an die öffentliche Adresse hinter Access und muss in Enable Banking eingetragen sein. Das Access-Cookie darf nicht auf `SameSite=Strict` stehen, weil die Weiterleitung von einer fremden Seite kommt. `state` wird bei jedem Rücksprung geprüft.
- **Cloudflare sieht mit:** Cloudflare beendet die TLS-Verbindung und kann den Inhalt der Seiten technisch einsehen. Das ist der Preis für diesen Zugang.
- **Aspire-Dashboard:** nur im internen Netz, nie über den Tunnel, da es Logs und Traces zeigt.
- **Geheimnisse:** Die privaten RSA-Schlüssel, einer je Person, liegen als Dateien auf dem Server und werden nur lesend eingebunden. Sie, die Zugangsdaten der Depotanbieter und das Tunnel-Token erscheinen nie in Repository, Image, Logs oder Datenbank.
- **Logs und Traces:** Keine IBANs, Beträge, Umsatztexte oder Tokens.

**Daten**

- **Speicherort:** Postgres läuft als eigener Container ohne veröffentlichten Port, mit einem Volume auf einem verschlüsselten Datenträger. Neue Hauptversionen nicht automatisch einspielen, sie brauchen eine Übernahme der Daten.
- **Übernahme aus SQLite:** Liegt in `Storage__Folder` noch eine `finance-buddy.db` und gibt es in Postgres kein Konto, übernimmt die Anwendung alle Daten daraus. Die Datei bleibt unverändert liegen und darf weg, sobald alles stimmt.
- **Backup:** Täglich mit `pg_dump`, verschlüsselt auf ein zweites Gerät. Das Volume einer laufenden Datenbank nicht einfach kopieren. Die Wiederherstellung einmal testen, bevor echte Historie entsteht, weil Banken alte Umsätze später oft nicht mehr liefern.
- **Überwachung:** Die Startseite zeigt je Bank den letzten erfolgreichen Abruf, Fehler und das Ablaufdatum der Freigabe.
- **Updates:** Eine Schemaänderung gelingt ganz oder gar nicht. Ein Backup entsteht davor nicht von selbst.

## Offene Entscheidungen

| Frage | Annahme bis dahin | Auswirkung |
|---|---|---|
| Welcher automatische Weg je Depotanbieter? | Schnittstelle, sonst Scraping, sonst CSV-Datei | Umfang des Scrapers, Freigaben von Hand, Nutzungsbedingungen |
| Woher kommen die Kurse? | Ein Anbieter mit Tageskursen | Kosten, Abdeckung |
| Erlaubt Enable Banking den gemeinsamen Betrieb mit den Schlüsseln mehrerer Personen und den täglichen Abruf? | Ja, mit einer eigenen Anwendung je Person | Verknüpfung, Abrufplan |

## Lizenz

[MIT](LICENSE)
