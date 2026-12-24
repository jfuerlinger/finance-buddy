-- Beträge sind ganze Zahlen in der kleinsten Einheit der Währung (Euro: Cent).
-- Zeitpunkte sind UTC im Format yyyy-MM-ddTHH:mm:ssZ, Tage im Format yyyy-MM-dd.

CREATE TABLE IF NOT EXISTS people (
    id             INTEGER PRIMARY KEY,
    name           TEXT NOT NULL,
    application_id TEXT NOT NULL   -- eigene Anwendung bei Enable Banking, der Schlüssel steht nie hier
);

CREATE TABLE IF NOT EXISTS connections (
    id          INTEGER PRIMARY KEY,
    person_id   INTEGER REFERENCES people (id),  -- leer nur bei Freigaben aus der Zeit vor den Personen
    state       TEXT NOT NULL UNIQUE,
    bank_name   TEXT NOT NULL,
    country     TEXT NOT NULL,
    session_id  TEXT,             -- leer, solange die Freigabe bei der Bank noch offen ist
    valid_until TEXT
);

CREATE TABLE IF NOT EXISTS accounts (
    id                  INTEGER PRIMARY KEY,
    identification_hash TEXT NOT NULL UNIQUE,  -- bleibt über mehrere Freigaben gleich
    uid                 TEXT NOT NULL,         -- gilt nur für die aktuelle Freigabe
    connection_id       INTEGER NOT NULL REFERENCES connections (id),  -- die zuletzt erteilte Freigabe
    name                TEXT,
    iban                TEXT,
    currency            TEXT NOT NULL,
    last_synced_at      TEXT
);

-- Ein Gemeinschaftskonto gehört mehreren Personen und ist trotzdem nur ein Konto.
CREATE TABLE IF NOT EXISTS account_owners (
    account_id INTEGER NOT NULL REFERENCES accounts (id),
    person_id  INTEGER NOT NULL REFERENCES people (id),
    PRIMARY KEY (account_id, person_id)
);

CREATE TABLE IF NOT EXISTS balances (
    account_id     INTEGER NOT NULL REFERENCES accounts (id),
    type           TEXT NOT NULL,
    currency       TEXT NOT NULL,
    fetched_at     TEXT NOT NULL,
    amount_minor   INTEGER NOT NULL,
    reference_date TEXT,
    PRIMARY KEY (account_id, type, currency, fetched_at)
);

CREATE TABLE IF NOT EXISTS transactions (
    id           INTEGER PRIMARY KEY,
    account_id   INTEGER NOT NULL REFERENCES accounts (id),
    dedupe_key   TEXT NOT NULL,
    status       TEXT NOT NULL,   -- BOOK ist gebucht, alles andere wird bei jedem Abruf ersetzt
    booking_date TEXT,
    value_date   TEXT,
    amount_minor INTEGER NOT NULL,
    currency     TEXT NOT NULL,
    counterparty TEXT,
    description  TEXT,
    removed_at   TEXT,            -- gesetzt, wenn die Bank die Buchung nicht mehr liefert
    counterparty_account TEXT,    -- IBAN oder andere Kennung, fehlt etwa bei Kartenzahlungen
    bank_code            TEXT,    -- Art der Buchung laut Bank
    reference            TEXT,
    merchant_category    TEXT,    -- Händlerkategorie bei Kartenzahlungen (MCC)
    UNIQUE (account_id, dedupe_key)
);

CREATE TABLE IF NOT EXISTS fetch_attempts (
    account_id   INTEGER NOT NULL REFERENCES accounts (id),
    attempted_at TEXT NOT NULL
);
