# Bitpanda anbinden

Finance Buddy liest Bestände, Werte und Gewinne über die [öffentliche Schnittstelle](https://docs.public.bitpanda.com/) von Bitpanda. Aufträge kann es nicht erteilen.

1. Bei Bitpanda anmelden und unter **Account settings → API Keys** einen neuen Schlüssel anlegen.
2. Nur die Berechtigungen **balance** und **trading** wählen. „trading“ liest nur Namen und Kurse. Alles mit **write** weglassen.
3. Ein Ablaufdatum setzen, höchstens ein Jahr. Wenn der Server eine feste Adresse hat, die Liste erlaubter IP-Adressen einschalten.
4. Den Link in der E-Mail von Bitpanda bestätigen. Der Schlüssel wird nur einmal angezeigt.
5. Den Schlüssel in die Datei `bitpanda-<Name>.key` schreiben. Der Name steht genau so, wie er unter `EnableBanking:People` eingetragen ist, auch in der Groß- und Kleinschreibung. Die Datei kommt in denselben Ordner wie die `.pem`-Dateien, lokal `~/.finance-buddy/`, im Betrieb der Ordner aus `Storage__Folder`. Der Container muss sie lesen dürfen.
6. Unter „Einstellungen“ → „Verbindungen“ auf „Jetzt abrufen“ drücken. Ein Neustart ist nicht nötig.

Der Schlüssel gehört nie ins Repository, in die Datenbank oder in einen Chat. Zum Trennen die Datei löschen und den Schlüssel bei Bitpanda widerrufen.

**Noch nicht mit einem echten Konto getestet.** Die Beschreibung der Schnittstelle nennt keine Beispielwerte. Passt eine Antwort nicht, bricht der Abruf mit einer Meldung ab, und der letzte Bestand bleibt stehen.
