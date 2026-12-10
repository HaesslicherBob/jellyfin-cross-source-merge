// Mock for the preview: answers the settings page calls
// with data as the real server delivers it. Case selectable via ?fall=...
(function () {
    'use strict';
    var fall = (location.search.match(/fall=(\w+)/) || [])[1] || 'ok';

var ALTLASTEN = {
    stand: new Date(Date.now() - 47 * 60000).toISOString(),
    bekannt: true,
    gesamt: 4,
    zeilen: [
        { Art: 'Ordner', Pfad: '/media/movies/21 Jump Street (2012) [tmdbid-6468]', Name: '21 Jump Street (2012) [tmdbid-6468]', Kategorie: '/media/movies', Dateien: 3, Bytes: 214, Geaendert: new Date(Date.now() - 26 * 3600000).toISOString() },
        { Art: 'Ordner', Pfad: '/media/series/The Godfather (1972) [tmdbid-238]', Name: 'The Godfather (1972) [tmdbid-238]', Kategorie: '/media/series', Dateien: 12, Bytes: 1840, Geaendert: new Date(Date.now() - 74 * 3600000).toISOString() },
        { Art: 'Datei', Pfad: '/media/series/Knightfall (2017) [tmdbid-73117]/Season 01/Knightfall (2017) [tmdbid-73117] - S01E01 - 2 Stream.nfo', Name: 'Knightfall (2017) [tmdbid-73117] - S01E01 - 2 Stream.nfo', Kategorie: '/media/series', Dateien: 1, Bytes: 2048, Geaendert: new Date(Date.now() - 20 * 3600000).toISOString() },
        { Art: 'Datei', Pfad: '/media/movies/Halloween (1978) [tmdbid-948]/Halloween (1978) [tmdbid-948] - 3 NAS.mkv', Name: 'Halloween (1978) [tmdbid-948] - 3 NAS.mkv', Kategorie: '/media/movies', Dateien: 1, Bytes: 141, Geaendert: new Date(Date.now() - 52 * 3600000).toISOString() }
    ]
};

    var KONFIG = {
        Quellen: [
            { Name: 'Local movies', Kennung: 'Local', Art: 'Lokal', Rang: 1, Pfad: '/mnt/disc1/movies', StandardKategorie: 'Filme', Schatten: false },
            { Name: 'Stream movies', Kennung: 'Stream', Art: 'Stream', Rang: 2, Pfad: '/mnt/streamed/movies', StandardKategorie: 'Filme', Schatten: false },
            { Name: 'NAS movies', Kennung: 'NAS', Art: 'Nas', Rang: 3, Pfad: '/mnt/nas/movies', StandardKategorie: 'Filme', Schatten: true },
            { Name: 'Local series', Kennung: 'Local', Art: 'Lokal', Rang: 1, Pfad: '/mnt/disc1/series', StandardKategorie: 'Serien', Schatten: false },
            { Name: 'NAS series', Kennung: 'NAS', Art: 'Nas', Rang: 3, Pfad: '/mnt/nas/series', StandardKategorie: 'Serien', Schatten: true }
        ],
        Kategorien: [
            { Name: 'Filme', IstSerie: false, Zielpfad: '/srv/merged-filme', Muster: '', Standard: true },
            { Name: 'Serien', IstSerie: true, Zielpfad: '/srv/merged-serien', Muster: '', Standard: true },
            { Name: 'Dokumentationen', IstSerie: false, Zielpfad: '/srv/merged-dokumentation', Muster: 'Doku;Dokumentation', Standard: false }
        ],
        TmdbSchluessel: fall === 'leer' ? '' : 'abc123',
        OmdbSchluessel: '',
        TmdbSprache: 'de-DE',
        IntervallMinuten: 15,
        SicherungenBehalten: 20,
        NfoSchreiben: true,
        NfoJahrKorrigieren: true,
        Aufraeumen: false,
        PruefIntervallMinuten: 5,
        AufraeumenTage: 30,
        FremdeProzesseBeenden: false,
        NurPlanen: false,
        BeimStart: true
    };

    var ZEILEN = [
        { ordner: 'The Godfather (1972)', quelle: 'Local movies', istId: '', istHerkunft: '', istName: 'The Godfather', istJahr: 1972, ziel: '', status: 'ohne-kennung', kategorien: [] },
        { ordner: 'Dune Part Two (2024) 2160p', quelle: 'Stream movies', istId: '693134', istHerkunft: 'name', istName: 'Dune: Part Two', istJahr: 2024, ziel: 'Filme/Dune Part Two (2024) [tmdbid-693134]', status: 'zugeordnet', kategorien: ['Filme'] },
        { ordner: 'Tiefsee - Leben im Dunkeln', quelle: 'NAS movies', istId: '', istHerkunft: '', istName: 'Tiefsee - Leben im Dunkeln', istJahr: null, ziel: '', status: 'ohne-info', kategorien: ['Dokumentationen'] },
        { ordner: 'Training Day (2002)', quelle: 'Local movies', istId: '2034', istHerkunft: 'nfo', istName: 'Training Day', istJahr: 2034, ziel: 'Filme/Training Day [tmdbid-2034] (2002)', status: 'zugeordnet', kategorien: ['Filme'] },
        { ordner: 'Alien 1979 REMASTERED', quelle: 'Stream movies', istId: '', istHerkunft: '', istName: 'Alien', istJahr: 1979, ziel: '', status: 'offen', kategorien: [] },
        { ordner: 'Blade Runner 2049 (2017)', quelle: 'Local movies', istId: '335984', istHerkunft: 'bibliothek', istName: 'Blade Runner 2049', istJahr: 2017, ziel: 'Filme/Blade Runner 2049 (2017) [tmdbid-335984]', status: 'zugeordnet', kategorien: ['Filme'] },
        { ordner: 'Planet Erde II', quelle: 'NAS movies', istId: '', istHerkunft: '', istName: 'Planet Erde II', istJahr: 2016, ziel: '', status: 'ohne-kennung', kategorien: [] },
        { ordner: 'Heat (1995)', quelle: 'Local movies', istId: '949', istHerkunft: 'hand', istName: 'Heat', istJahr: 1995, ziel: 'Filme/Heat (1995) [tmdbid-949]', status: 'zugeordnet', kategorien: [] },
        { ordner: 'Chinatown (1974)', quelle: 'Stream movies', istId: '', istHerkunft: '', istName: 'Chinatown', istJahr: 1974, ziel: '', status: 'offen', kategorien: [] },
        { ordner: 'Akira (1988)', quelle: 'NAS movies', istId: '149', istHerkunft: 'name', istName: 'Akira', istJahr: 1988, ziel: 'Filme/Akira (1988) [tmdbid-149]', status: 'zugeordnet', kategorien: ['Filme'] },
        { ordner: 'Unbekannt 04', quelle: 'Stream movies', istId: '', istHerkunft: '', istName: '', istJahr: null, ziel: '', status: 'offen', kategorien: [], fehlt: true },
        { ordner: 'Stalker (1979)', quelle: 'Local movies', istId: '1398', istHerkunft: 'nfo', istName: 'Stalker', istJahr: 1979, ziel: 'Filme/Stalker (1979) [tmdbid-1398]', status: 'zugeordnet', kategorien: ['Filme'] }
    ];

    ZEILEN.forEach(function (z) {
        z.art = z.art || 'movie';
        z.pfad = '/mnt/' + (z.quelle.indexOf('NAS') >= 0 ? 'nas' : z.quelle.indexOf('Stream') >= 0 ? 'streamed' : 'disc1') + '/movies/' + z.ordner;
    });
    ZEILEN.push({ ordner: 'Knightfall (2017)', quelle: 'NAS series', art: 'series', pfad: '/mnt/nas/series/Knightfall (2017)', istId: '73117', istHerkunft: 'bibliothek', istName: 'Knightfall', istJahr: 2017, ziel: 'Serien/Knightfall (2017) [tmdbid-73117]', status: 'zugeordnet', kategorien: [] });

    var BESTAND = {
        seite: 1, seiten: 8, gesamt: 387, gefiltert: 96, offen: 31, ignoriert: 2, ohneMedium: 4, fremdeStandard: 'Serien',
        kategorien: ['Filme', 'Dokumentationen'],
        fremdeKategorien: ['Serien', 'TV-Sendungen'],
        quellen: ['Local movies', 'Stream movies', 'NAS movies', 'Local series', 'NAS series'],
        standardKategorie: 'Filme',
        tmdbSchluessel: true,
        omdbSchluessel: false,
        zeilen: ZEILEN
    };

    var STATUS = {
        ok: { ergebnis: 'ok', laeuft: false, fortschritt: 100, phase: 'fertig', intervall: 15,
              letztesEnde: new Date(Date.now() - 12 * 60000).toISOString(), dauer: 11.9,
              gesetzt: 0, unveraendert: 80054, fehler: 0, meldung: '0 created, 80054 unchanged' },
        warnung: { ergebnis: 'ok', warnung: 'Der Zielordner nimmt keine Verweise auf (Windows ohne Entwicklermodus). Es wurde nichts geschrieben.',
                   laeuft: false, fortschritt: 100, phase: 'fertig', intervall: 15,
                   letztesEnde: new Date(Date.now() - 90 * 60000).toISOString(), dauer: 2.4,
                   gesetzt: 0, unveraendert: 0, fehler: 0, meldung: '' },
        laeuft: { ergebnis: 'laeuft', laeuft: true, fortschritt: 42, phase: 'Verweise setzen', intervall: 15,
                  letzterStart: new Date(Date.now() - 30 * 60000).toISOString(),
                  letztesEnde: null, dauer: 11.9,
                  gesetzt: 128, unveraendert: 79000, fehler: 0, meldung: '' },
        nie: { ergebnis: 'unbekannt', laeuft: false, intervall: 0 },
        leer: { ergebnis: 'unbekannt', laeuft: false, intervall: 0 }
    };

    var SICHERUNGEN = { eintraege: [
        { name: 'zustand-20261122-105134.json', zeit: new Date(Date.now() - 12 * 60000).toISOString(), groesse: 184320 },
        { name: 'zustand-20261122-103012.json', zeit: new Date(Date.now() - 32 * 60000).toISOString(), groesse: 183808 },
        { name: 'zustand-20261121-221044.json', zeit: new Date(Date.now() - 13 * 3600000).toISOString(), groesse: 181760 }
    ] };

    if (fall === 'leer') {
        KONFIG.Quellen = []; KONFIG.Kategorien = []; KONFIG.NurPlanen = true; KONFIG.IntervallMinuten = 0; KONFIG.BeimStart = false;
    }

    function P(v, fehler) {
        return { then: function (a, b) { setTimeout(function () { (fehler ? b : a) && (fehler ? b : a)(v); }, 260); return this; } };
    }

    window.ApiClient = {
        getUrl: function (pfad, q) {
            var s = Object.keys(q || {}).map(function (k) { return k + '=' + encodeURIComponent(q[k]); }).join('&');
            return '/' + pfad + (s ? '?' + s : '');
        },
        getPluginConfiguration: function () { return P(JSON.parse(JSON.stringify(KONFIG))); },
        updatePluginConfiguration: function (id, c) { Object.assign(KONFIG, c); return P(undefined); },

        ajax: function (o) {
            var u = o.url || '';
            if (o.type === 'POST' && u.indexOf('Lauf') >= 0) { return P({ nurPlanen: false }); }
            if (o.type === 'POST' && u.indexOf('Aufraeumen/Entfernen') >= 0) {
                var n = (JSON.parse(o.data || '{}').pfade || []).length || 4;
                return P({ entfernt: n, fehler: 0, meldung: n + ' entries moved to "-alt/aufraeumen".' });
            }
            if (u.indexOf('Aufraeumen') >= 0) { return P(ALTLASTEN); }
            if (o.type === 'DELETE') { return P({ entfernt: true }); }
            if (o.type === 'POST' && u.indexOf('Ignorieren') >= 0) {
                var b = JSON.parse(o.data || '{}');
                return P({ geaendert: (b.pfade || []).length, ignoriert: (b.pfade || []).length });
            }
            if (o.type === 'POST' && u.indexOf('Sicherung') >= 0) { return P({ name: 'zustand-neu.json', meldung: 'ok' }); }
            if (u.indexOf('Status') >= 0) { return P(STATUS[fall] || STATUS.ok); }
            if (u.indexOf('Sicherungen') >= 0) { return P(SICHERUNGEN); }
            if (u.indexOf('Kennung/Suche') >= 0) { return P({ gefunden: true, titel: 'The Godfather', jahr: 1972, tmdbId: 238, hinweis: 'über Titel gefunden' }); }
            if (u.indexOf('Kennung') >= 0) { return P({ gefunden: true, titel: 'The Godfather', jahr: 1972, tmdbId: '238' }); }
            if (o.type === 'POST' && u.indexOf('Zuordnung') >= 0) { return P({ name: 'The Godfather', jahr: 1972, tmdbId: '238' }); }
            if (o.type === 'POST' && u.indexOf('Kategorie') >= 0) { return P({ kategorien: JSON.parse(o.data || '{}').Kategorien || [] }); }
            if (u.indexOf('Bestand') >= 0) { return P(BESTAND); }
            return P({});
        }
    };
})();
