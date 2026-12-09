// Page probe: click through configPage.html without Jellyfin.
// Usage: npm install && node seitenprobe.js
const fs = require('fs');
const path = require('path');
const { JSDOM } = require('jsdom');

const seite = path.join(__dirname, '..', '..', 'src', 'Jellyfin.Plugin.CrossSourceMerge', 'Configuration', 'configPage.html');
const html = fs.readFileSync(seite, 'utf8');

const attrappe = `
<script>
window.__aufrufe = [];
window.__configAufrufe = 0;
function P(v) {
    return { then: function (a, b) { setTimeout(function () { try { a && a(v); } catch (e) { window.__fehler = (window.__fehler || []).concat(String(e)); } }, 0); return this; } };
}
function KONFIG() {
    return { Quellen: [{ Name: 'Lokal', Kennung: '1 Lokal', Art: 'Lokal', Rang: 10, Pfad: '/q', StandardKategorie: '', FilmePfad: '/alt/filme' }],
             Kategorien: [{ Name: 'Filme', IstSerie: false, Zielpfad: '/z/filme', Standard: true },
                          { Name: 'Dokumentationen', IstSerie: false, Zielpfad: '/z/doku' },
                          { Name: 'Serien', IstSerie: true, Zielpfad: '/z/serien', Standard: true }],
             TmdbSprache: 'de-DE', IntervallMinuten: 15, SicherungenBehalten: 20 };
}
var BESTAND = {
    seiten: 1, gesamt: 2,
    kategorien: ['Filme', 'Dokumentationen'], standardKategorie: 'Filme', fremdeStandard: 'Serien', offen: 1, tmdbSchluessel: true,
    zeilen: [
        { art: 'movie', ordner: 'Irgendein Film (2020)', quelle: '1 Lokal', pfad: '/q/Irgendein Film (2020)',
          istId: '123', istHerkunft: 'name', istName: 'Irgendein Film', istJahr: 2020,
          ziel: 'filme/Irgendein Film (2020)', status: 'zugeordnet', kategorien: [] },
        { art: 'movie', ordner: 'Tiefsee Doku (2019)', quelle: '1 Lokal', pfad: '/q/Tiefsee Doku (2019)',
          istId: '456', istHerkunft: 'nfo', istName: 'Tiefsee Doku', istJahr: 2019,
          ziel: 'filme/Tiefsee Doku (2019)', status: 'zugeordnet', kategorien: ['Filme', 'Dokumentationen'] }
    ]
};
window.ApiClient = {
    getUrl: function (pfad, q) {
        var s = Object.keys(q || {}).map(function (k) { return k + '=' + encodeURIComponent(q[k]); }).join('&');
        return '/fake/' + pfad + (s ? '?' + s : '');
    },
    getPluginConfiguration: function () { window.__configAufrufe++; return P(KONFIG()); },
    updatePluginConfiguration: function (id, c) { window.__aufrufe.push({ art: 'config', c: c }); return P(undefined); },
    ajax: function (o) {
        window.__aufrufe.push({ art: o.type || 'GET', url: o.url, koerper: o.data ? JSON.parse(o.data) : null });
        if (/Kennung\\/Suche/.test(o.url)) { return P({ gefunden: true, titel: 'Tiefsee', jahr: 2019, tmdbId: '99' }); }
        if (o.type === 'POST' && /Ignorieren/.test(o.url)) { return P({ geaendert: 1, ignoriert: 1 }); }
        if (o.type === 'POST' && /Zuordnung/.test(o.url)) { return P({ name: 'Tiefsee', jahr: 2019, tmdbId: '99' }); }
        if (o.type === 'POST') {
            var k = o.data ? JSON.parse(o.data).Kategorien : [];
            return P({ ordner: 'x', kategorien: k });
        }
        if (o.url.indexOf('Bestand') >= 0) { return P(BESTAND); }
        if (o.url.indexOf('Status') >= 0) { return P({ ergebnis: 'ok', fortschritt: 100, phase: 'fertig', intervall: 15 }); }
        return P({});
    }
};
window.Dashboard = { alert: function () {}, processPluginConfigurationUpdateResult: function () {} };
</script>
`;

let fehler = 0;
function pruefe(was, soll, ist) {
    const ok = String(soll) === String(ist);
    if (!ok) fehler++;
    console.log((ok ? '  ok   ' : '  FAIL ') + was + (ok ? '' : '\n       expected: ' + soll + '\n       actual:   ' + ist));
}
const warte = (ms) => new Promise(r => setTimeout(r, ms));

(async () => {
    // Stylesheet sanity: if the palette is not defined, the whole page falls
    // back to inherited grey and the marks turn invisible.
    const stil = (html.match(/<style[^>]*>([\s\S]*?)<\/style>/) || [])[1] || '';
    let offen = 0, zerbrochen = false;
    for (const m of stil.matchAll(/\/\*|\*\//g)) {
        if (m[0] === '/*') { offen++; } else { offen--; if (offen < 0) { zerbrochen = true; } }
    }
    pruefe('styles have balanced comments', 'true', String(offen === 0 && !zerbrochen));
    const definiert = new Set([...stil.matchAll(/(--csm-[a-z0-9-]+)\s*:/g)].map(m => m[1]));
    const benutzt = new Set([...stil.matchAll(/var\(\s*(--csm-[a-z0-9-]+)/g)].map(m => m[1]));
    const fehlend = [...benutzt].filter(v => !definiert.has(v));
    pruefe('every --csm variable is defined' + (fehlend.length ? ' (missing: ' + fehlend.join(', ') + ')' : ''), '0', fehlend.length);

    const dom = new JSDOM(html.replace('<head>', '<head>' + attrappe), {
        runScripts: 'dangerously', pretendToBeVisual: true, url: 'http://127.0.0.1/fake'
    });
    const w = dom.window;
    const d = w.document;
    await warte(300);
    pruefe('no exception while starting', 'undefined', String(w.__fehler));

    const tab = (name) => [...d.querySelectorAll('.csm-tab')].find(t => t.getAttribute('data-tab') === name);
    const knopfMit = (wurzel, text) => [...wurzel.querySelectorAll('button')].find(b => b.textContent.trim() === text);
    const posts = (re) => w.__aufrufe.filter(a => a.art === 'POST' && re.test(a.url));

    // Overview: sources and targets drawn, to-do list filled
    pruefe('overview shows the source', 'true', /Lokal/.test(d.getElementById('flussBild').textContent));
    pruefe('to-do list names open titles', 'true', /need an id|needs an id/.test(d.getElementById('aufgabenListe').textContent));

    tab('zuordnungen').click();
    await warte(400);
    let zeilen = d.querySelectorAll('#titelListe .csm-zeile');
    pruefe('two rows rendered', 2, zeilen.length);

    zeilen[0].click();
    await warte(50);
    const detail = d.getElementById('detailInhalt');
    pruefe('editor opens for the row', 'Irgendein Film (2020)', detail.querySelector('h3').textContent);
    pruefe('toggle per category and default', 'Filme|Dokumentationen|Default',
        [...detail.querySelectorAll('button.kat')].map(b => b.textContent).join('|'));
    pruefe('only default is on without a mapping', 'false|false|true',
        [...detail.querySelectorAll('button.kat')].map(b => b.getAttribute('aria-pressed')).join('|'));
    pruefe('status line names the default', 'true', /default target \(Filme\)/.test(detail.textContent));

    w.__aufrufe.length = 0;
    knopfMit(detail, 'Dokumentationen').click();
    await warte(100);
    pruefe('category click sends one category', 'Dokumentationen', posts(/Kategorie/).pop().koerper.Kategorien.join('|'));
    knopfMit(d.getElementById('detailInhalt'), 'Filme').click();
    await warte(100);
    pruefe('second click sends both', 'Dokumentationen,Filme', posts(/Kategorie/).pop().koerper.Kategorien.join(','));
    knopfMit(d.getElementById('detailInhalt'), 'Default').click();
    await warte(100);
    pruefe('default sends an empty list', '', posts(/Kategorie/).pop().koerper.Kategorien.join(','));

    // The second row keeps its saved multi-selection
    d.querySelectorAll('#titelListe .csm-zeile')[1].click();
    await warte(50);
    pruefe('saved multi-selection is visible', 'true|true|false',
        [...d.querySelectorAll('#detailInhalt button.kat')].map(b => b.getAttribute('aria-pressed')).join('|'));

    // A film that is really a series: searches as series, files into the series tree on apply
    const schalter = d.querySelector('#detailInhalt input.wipp');
    pruefe('series switch on a film row', 'true', !!schalter);
    w.__aufrufe.length = 0;
    schalter.click();
    await warte(100);
    const suche = w.__aufrufe.filter(a => /Kennung\/Suche/.test(a.url)).pop();
    pruefe('switch searches as series', 'true', !!suche && /serie=true/.test(suche.url));
    w.__aufrufe.length = 0;
    knopfMit(d.getElementById('detailInhalt'), 'Apply').click();
    await warte(200);
    const zuordnung = posts(/Zuordnung/)[0];
    pruefe('apply keeps the film namespace', 'movie', zuordnung && zuordnung.koerper.Art);
    pruefe('apply marks it as a series', 'true', String(zuordnung && zuordnung.koerper.Serie));
    const katPost = posts(/Kategorie/)[0];
    pruefe('apply files it into the series tree', 'true', !!katPost && katPost.koerper.Kategorien.indexOf('Serien') >= 0);
    pruefe('row shows it as applied', 'true', /Applied/.test(d.querySelectorAll('#titelListe .csm-zeile')[1].textContent));

    // Errors: the server's hint reaches the editor and a notice
    const echtesAjax = w.ApiClient.ajax;
    w.ApiClient.ajax = function (o) {
        if (o.type === 'POST' && /Zuordnung/.test(o.url)) {
            return { then: function (a, b) {
                setTimeout(function () { b({ status: 400, json: function () { return w.Promise.resolve({ hinweis: 'TMDB does not know this id' }); } }); }, 0);
                return this;
            } };
        }
        return echtesAjax(o);
    };
    d.querySelectorAll('#titelListe .csm-zeile')[0].click();
    await warte(50);
    const anwenden = knopfMit(d.getElementById('detailInhalt'), 'Apply & next');
    anwenden.click();
    pruefe('apply is busy while saving', 'true', anwenden.disabled && anwenden.classList.contains('arbeitet'));
    await warte(100);
    pruefe('server hint shows in the editor', 'TMDB does not know this id', d.querySelector('#detailInhalt .csm-treffer').textContent);
    pruefe('apply is usable again', 'false', String(anwenden.disabled));
    pruefe('error appears as a notice', 'true', /TMDB does not know this id/.test(d.getElementById('toasts').textContent));
    w.ApiClient.ajax = echtesAjax;

    // Refresh bypasses the cache; switching tabs keeps a fresh list
    w.__aufrufe.length = 0;
    d.getElementById('btnNeu').click();
    await warte(200);
    pruefe('rescan requests erneuern', 'true', /erneuern=true/.test(w.__aufrufe.filter(a => /Bestand/.test(a.url)).pop().url));
    w.__aufrufe.length = 0;
    tab('uebersicht').click();
    tab('zuordnungen').click();
    await warte(200);
    pruefe('tab switch keeps a fresh list', '0', w.__aufrufe.filter(a => /Bestand/.test(a.url)).length);

    // Only the newest list answer counts
    let spaet = null;
    w.ApiClient.ajax = function (o) {
        if (/Bestand/.test(o.url) && /suche=alt/.test(o.url)) {
            return { then: function (a) { spaet = function () { a({ seiten: 1, zeilen: [] }); }; return this; } };
        }
        return echtesAjax(o);
    };
    const suchfeld = d.getElementById('txtSuche');
    suchfeld.value = 'alt';
    suchfeld.dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Enter' }));
    suchfeld.value = '';
    suchfeld.dispatchEvent(new w.KeyboardEvent('keydown', { key: 'Escape' }));
    await warte(100);
    spaet();
    await warte(50);
    pruefe('a late answer does not overwrite a newer one', 2, d.querySelectorAll('#titelListe .csm-zeile').length);
    w.ApiClient.ajax = echtesAjax;

    // Bulk ignore
    const box = d.querySelector('#titelListe .csm-zeile input.box');
    box.click();
    pruefe('selection shows bulk actions', 'false', String(d.getElementById('auswahlKnoepfe').hidden));
    w.__aufrufe.length = 0;
    d.getElementById('btnIgnorieren').click();
    await warte(100);
    const ign = posts(/Ignorieren/)[0];
    pruefe('ignore sends the folder path', '/q/Irgendein Film (2020)', ign && ign.koerper.pfade.join('|'));

    // Sources & targets: draft, validation, save bar
    tab('quellen').click();
    await warte(50);
    const leiste = d.getElementById('speicherLeiste');
    pruefe('no save bar without changes', 'true', String(leiste.hidden));
    const katPfad = d.querySelector('#kategorienListe .csm-eintrag input[data-feld="Zielpfad"]');
    const alterPfad = katPfad.value;
    katPfad.value = '';
    katPfad.dispatchEvent(new w.Event('input'));
    await warte(200);
    pruefe('save bar appears', 'false', String(leiste.hidden));
    pruefe('problem is named', 'true', /folder the links/.test(d.getElementById('speicherText').textContent));
    pruefe('card is marked', 'true', katPfad.closest('.csm-eintrag').classList.contains('falsch'));
    w.__aufrufe.length = 0;
    d.getElementById('btnSpeichern').click();
    await warte(200);
    pruefe('no save with a problem', 'false', !!w.__aufrufe.find(a => a.art === 'config'));

    katPfad.value = alterPfad;
    katPfad.dispatchEvent(new w.Event('input'));
    await warte(200);
    pruefe('undoing an edit hides the save bar', 'true', String(leiste.hidden));

    const name = d.querySelector('#quellenListe .csm-eintrag input[data-feld="Name"]');
    name.value = 'Lokale Platte';
    name.dispatchEvent(new w.Event('input'));
    await warte(200);
    pruefe('dirty marker on the tab', 'false', String(d.getElementById('dirtyQuellen').hidden));
    const vorher = w.__configAufrufe;
    d.getElementById('btnSpeichern').click();
    await warte(300);
    const gespeichert = w.__aufrufe.find(a => a.art === 'config');
    pruefe('valid change is saved', 'Lokale Platte', gespeichert && gespeichert.c.Quellen[0].Name);
    pruefe('unknown source fields travel along', '/alt/filme', gespeichert && gespeichert.c.Quellen[0].FilmePfad);
    pruefe('configuration is reloaded', 'true', w.__configAufrufe > vorher);
    pruefe('confirmation appears despite 204', 'true', /saved/i.test(d.getElementById('toasts').textContent));

    // Two sources with the same priority for movies are refused
    d.getElementById('btnQuelle').click();
    await warte(50);
    const karten = d.querySelectorAll('#quellenListe .csm-eintrag');
    const neu = karten[karten.length - 1];
    [['Name', 'Zweite'], ['Kennung', 'NAS'], ['Pfad', '/n'], ['Rang', '10']].forEach(([f, v]) => {
        const e = neu.querySelector('input[data-feld="' + f + '"]');
        e.value = v; e.dispatchEvent(new w.Event('input'));
    });
    await warte(200);
    pruefe('duplicate priority is reported', 'true', /Priority 10 is also used/.test(neu.textContent));
    pruefe('no exception error in the page', 'undefined', String(w.__fehler));

    console.log(fehler === 0 ? 'PAGE OK' : 'PAGE FAIL (' + fehler + ')');
    process.exit(fehler === 0 ? 0 : 1);
})().catch(e => { console.error('Exception:', e); process.exit(2); });
