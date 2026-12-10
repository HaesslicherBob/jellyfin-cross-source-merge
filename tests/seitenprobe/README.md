# Seitenprobe

Prueft die Konfigurationsseite ohne Jellyfin: `configPage.html` wird geladen,
`ApiClient` und `Dashboard` werden durch eine Attrappe ersetzt, danach klickt
das Skript wie ein Benutzer.

```bash
cd tests/seitenprobe
npm install
node seitenprobe.js
```

Geprueft wird unter anderem:

* the category switches in the title editor (several at once, *Default* clears),
* "this is really a series" searches as series and files into the series tree,
* the server's hint reaches the editor and a notice when *Apply* fails,
* that the save bar names a missing target folder and refuses to save,
* that undoing an edit hides the save bar again, and unknown fields survive a save,
* that the confirmation appears even on `204 No Content`,
* that **Rescan** bypasses the cache with `erneuern=true`,
* that a priority used twice is reported while typing.

Die Attrappe antwortet absichtlich so wie Jellyfin: `updatePluginConfiguration`
liefert keinen Inhalt.
