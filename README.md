# Finance Buddy

Private Finanzübersicht nach dem Vorbild von [Finanzfluss Copilot](https://finanzfluss.de/copilot): alle Konten, Umsätze und Depots an einem Ort, mit Vermögensverlauf und kategorisierten Ausgaben.

> **Stand: Entwurf, noch kein Anwendungscode.** Dieses Dokument legt Umfang, Technik und Architektur fest.
>
> **[Annahme]** markiert, was noch nicht bestätigt ist. Die offenen Punkte stehen gesammelt unter [Offene Entscheidungen](#offene-entscheidungen).

> [!WARNING]
> Dieses Repository ist öffentlich. Private Schlüssel, Tokens, Kontodaten, Depot-Exporte und Datenbankdateien gehören niemals hinein, auch nicht als Testdaten.

## Umfang

| Stufe | Inhalt |
|---|---|
| **1. Konten** | Banken über Enable Banking verbinden, Salden und Umsätze täglich abrufen, Kontenliste und Umsatzliste mit Suche |
| **2. Ausgaben** | Kategorien, Regeln zur automatischen Zuordnung, Einnahmen, Ausgaben und Sparquote je Monat |
| **3. Depots** | Positionen und Buchungen übernehmen, Kurse laden, Wert und Gewinn je Position |
| **4. Vermögen** | Gesamtvermögen über die Zeit, Aufteilung nach Anlageklasse, manuelle Werte wie Bargeld oder Kredite |
| **Später** | Zeitgewichtete Rendite, Dividendenübersicht, Budgets, Vergleich mit Indizes |

**Nicht vorgesehen:** Überweisungen oder Wertpapieraufträge (die Anwendung liest nur), Nutzung durch Dritte, Steuerberechnung, native Apps für iOS und Android.

**[Annahme]** Es gibt eine Anmeldung für einen Haushalt und keine getrennten Benutzer mit eigenen Rechten.

## Technik

**[Annahme]** Die Auswahl ist eine Empfehlung und noch nicht bestätigt.

| Bereich | Empfehlung | Begründung |
|---|---|---|
| Sprache und Laufzeit | C# mit .NET 10 (LTS) | [Support bis 14.11.2028](https://dotnet.microsoft.com/en-us/platform/support/policy). `decimal` rechnet Geldbeträge und Stückzahlen ohne Rundungsfehler von Gleitkommazahlen. |
| Oberfläche | Blazor Web App, [interaktiv am Server gerendert](https://learn.microsoft.com/aspnet/core/blazor/components/render-modes) | Eine Sprache für alles, keine eigene Web-API nötig. Bankdaten und Schlüssel bleiben am Server. |
| Hintergrundabruf | `BackgroundService` in derselben Anwendung | Ein täglicher Lauf braucht keinen eigenen Dienst. |
| Datenbank | SQLite mit EF Core | Eine Datei, einfaches Backup, für einen Haushalt ausreichend. |
| Auslieferung | Ein Docker-Container | Gleicher Ablauf am Entwicklungsrechner und im Betrieb. |
| Tests | xUnit, API-Antworten aus erfundenen JSON-Dateien | Tests laufen ohne Bankzugang. |

**Verworfene Alternativen**

- **TypeScript mit Node.js und React:** mehr fertige Diagramme und UI-Bausteine, dafür mehr Einzelpakete zu pflegen. Beträge brauchen eine Zusatzbibliothek oder durchgehend Ganzzahlen.
- **Python mit FastAPI und React:** stark bei Auswertungen und Datei-Import, dafür zwei Sprachen und zwei Builds.
- **PostgreSQL statt SQLite:** erst sinnvoll, wenn mehrere Prozesse gleichzeitig schreiben.

SQLite hat keinen eigenen Dezimaltyp, und EF Core kann [`DateTimeOffset` dort nicht in SQL sortieren oder vergleichen](https://learn.microsoft.com/ef/core/providers/sqlite/limitations). Daher gelten die Regeln unter [Datenmodell](#datenmodell).

## Architektur

Eine Anwendung mit klar getrennten Modulen. Jede Datenquelle steckt hinter einer Schnittstelle, damit ein Depotanbieter oder eine Kursquelle austauschbar bleibt.

```mermaid
flowchart LR
    Browser["Browser"] --> UI["Oberfläche (Blazor)"]
    subgraph App["Finance Buddy (ein Container)"]
        UI --> Core["Auswertung: Kategorien, Vermögen, Rendite"]
        Job["Täglicher Abruf"] --> Bank["Kontenquelle"]
        Job --> Price["Kursquelle"]
        UI --> Import["Depot-Import"]
        Core --> DB[("SQLite")]
        Bank --> DB
        Price --> DB
        Import --> DB
    end
    Bank --> EB["Enable Banking API"]
    EB --> Banks["Banken"]
    Price --> Quotes["Anbieter für Kursdaten"]
    Files["Depot-Export (CSV/PDF)"] --> Import
```

### Konten über Enable Banking

Der [Restricted Mode](https://enablebanking.com/docs/api/linked-accounts/) ist für die individuelle, nicht kommerzielle Nutzung mit eigenen Konten gedacht. Es braucht zwei getrennte Schritte:

1. **Konto verknüpfen:** Im Control Panel eine Production-Anwendung anlegen und jedes Konto über „Activate by linking accounts“ freischalten. Nicht verknüpfte Konten liefert die API nicht.
2. **Zugriff autorisieren:** Danach startet Finance Buddy selbst die Freigabe bei der Bank.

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

Alle österreichischen Banken arbeiten laut [Länderseite](https://enablebanking.com/docs/markets/at/) mit einer Weiterleitung zur Bank. Welche Kontoarten eine Bank tatsächlich liefert, zeigt erst der Test mit dem echten Konto.

### Depots

Enable Banking kennt [keinen Kontotyp für Wertpapierdepots](https://enablebanking.com/docs/api/reference/) (`CACC`, `CARD`, `CASH`, `LOAN`, `SVGS`, `OTHR`). Depots brauchen daher einen eigenen Weg.

**[Annahme]** Die erste Version übernimmt Depotbuchungen aus Dateien, die der Depotanbieter exportiert. Aus den Buchungen ergeben sich die Positionen. Kurse kommen täglich von einem Anbieter für Kursdaten, der noch auszuwählen ist. Bietet ein Depotanbieter eine offizielle Schnittstelle, kommt sie als weitere Quelle hinzu.

## Datenmodell

```mermaid
erDiagram
    BANK_CONNECTION ||--o{ ACCOUNT : liefert
    ACCOUNT ||--o{ BALANCE : hat
    ACCOUNT ||--o{ TRANSACTION : enthält
    CATEGORY |o--o{ TRANSACTION : ordnet
    CATEGORY ||--o{ CATEGORY_RULE : hat
    CATEGORY |o--o{ CATEGORY : gliedert
    PORTFOLIO ||--o{ PORTFOLIO_ENTRY : enthält
    SECURITY |o--o{ PORTFOLIO_ENTRY : betrifft
    SECURITY ||--o{ PRICE : hat
    ACCOUNT |o--o{ NET_WORTH_ITEM : bewertet
    PORTFOLIO |o--o{ NET_WORTH_ITEM : bewertet
```

| Tabelle | Zweck | Wichtige Felder |
|---|---|---|
| `bank_connection` | Freigabe bei einer Bank | Bank, Session-ID, gültig bis, Status, letzter Abruf |
| `account` | Giro-, Spar-, Karten-, Kredit- oder manuelles Konto | `identification_hash` (eindeutig, leer bei manuellen Konten), aktuelle Konto-ID, Name, Art, Währung |
| `balance` | Kontostand zu einem Zeitpunkt | Konto, Datum, Saldoart, Betrag |
| `transaction` | Umsatz | Konto, `dedup_key` (eindeutig je Konto), Buchungs- und Valutadatum, Betrag mit Vorzeichen, Gegenpartei, Text, Status, Kategorie, Herkunft der Kategorie |
| `category` | Kategorie mit optionaler Oberkategorie | Name, Art (Einnahme, Ausgabe, Umbuchung) |
| `category_rule` | Regel zur Zuordnung | Reihenfolge, Feld, Suchtext, Kategorie |
| `portfolio` | Depot | Name, Anbieter, Währung |
| `security` | Wertpapier | ISIN, Name, Anlageklasse, Währung |
| `portfolio_entry` | Kauf, Verkauf, Dividende, Gebühr, Steuer, Ein- oder Ausbuchung | Depot, Wertpapier, Datum, Art, Stückzahl, Kurs, Betrag, Importschlüssel |
| `price` | Tageskurs | Wertpapier, Datum, Kurs, Währung, Quelle |
| `net_worth_item` | Tageswert eines Kontos oder Depots | Datum, Konto oder Depot, Wert in EUR |

**Regeln**

- **Beträge** stehen als Ganzzahl in der kleinsten Währungseinheit (bei EUR in Cent), dazu immer die Währung. Stückzahlen und Kurse haben mehr Nachkommastellen und werden als Dezimaltext gespeichert.
- **Zeitpunkte** stehen in UTC, Buchungstage als reines Datum.
- **Wiedererkennung:** `dedup_key` ist die `entry_reference`. Fehlt sie, entsteht der Schlüssel aus Datum, Betrag, Gegenpartei, Text und einer laufenden Nummer für gleiche Umsätze am selben Tag.
- **Kategorien:** Eine von Hand gesetzte Kategorie wird nie von einer Regel überschrieben.
- **Umbuchungen** zwischen eigenen Konten zählen weder als Einnahme noch als Ausgabe. Sonst wäre die Sparquote falsch.
- **Positionen** werden aus den Depotbuchungen berechnet und nicht gespeichert.
- **Vermögensverlauf:** `net_worth_item` lässt sich aus Salden, Buchungen und Kursen neu berechnen. An Tagen ohne Abruf gilt der letzte bekannte Wert. Kredite zählen negativ.
- **Fremdwährungen** werden zum Tageskurs in EUR umgerechnet. **[Annahme]** Die Leitwährung ist EUR.

## Betrieb

**[Annahme]** Finance Buddy läuft als Docker-Container dauerhaft auf einem Gerät im Heimnetz und ist nicht aus dem Internet erreichbar.

- **Zugriff:** Anmeldung mit Passwort und HTTPS auch im Heimnetz. Von unterwegs nur über VPN.
- **Rückleitung der Bank:** Die Callback-Adresse muss in Enable Banking eingetragen sein. Geöffnet wird sie vom eigenen Browser, daher sollte eine Adresse im Heimnetz genügen. **[Annahme]** Die Doku nennt keine Regeln für `localhost` oder interne Adressen, das ist beim ersten Konto zu prüfen.
- **Geheimnisse:** Der private RSA-Schlüssel liegt als Datei außerhalb des Repositorys und wird nur lesend in den Container eingebunden. Er erscheint nie in Logs oder in der Datenbank.
- **Daten:** Die SQLite-Datei liegt in einem eigenen Volume auf einem verschlüsselten Datenträger.
- **Backup:** Täglich über die Backup-Funktion von SQLite, verschlüsselt auf ein zweites Gerät. Eine laufende Datenbankdatei nicht einfach kopieren. Die Wiederherstellung einmal testen, bevor echte Historie entsteht, weil Banken alte Umsätze später oft nicht mehr liefern.
- **Überwachung:** Die Startseite zeigt je Bank den letzten erfolgreichen Abruf, Fehler und das Ablaufdatum der Freigabe.
- **Logs:** Keine IBANs, Beträge, Umsatztexte oder Tokens.
- **Updates:** Schemaänderungen laufen beim Start als EF-Core-Migration, davor entsteht automatisch ein Backup.

## Offene Entscheidungen

| Frage | Annahme bis dahin | Auswirkung |
|---|---|---|
| Welche Technik? | C# mit .NET 10 und Blazor | Gesamter Code |
| Wo läuft die Anwendung? | Docker-Container im Heimnetz | Anmeldung, Callback-Adresse, Backup |
| Welche Banken und Kontoarten? | Österreichische Privatkonten | Umfang des ersten Abrufs |
| Welche Depotanbieter? | Import aus Dateien | Importformate, Kursquelle |
| Nur eigene oder auch gemeinsame und Konten anderer Haushaltsmitglieder? | Ein Haushalt, eine Anmeldung | Verknüpfung bei Enable Banking, Datenmodell. Die [Nutzungsbedingungen](https://enablebanking.com/terms) (Abschnitt „Restriction of Use“) sind dazu noch zu prüfen. |

## Lizenz

[MIT](LICENSE)
