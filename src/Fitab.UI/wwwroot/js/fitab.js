// Interop minimo. Tutto il resto dell'app e' C#: qui stanno solo le due cose
// che dal lato .NET non si possono fare.

window.fitab = {

    // Avvisa .NET quando l'app passa in background, cosi' il polling della
    // schermata live si sospende invece di continuare a interrogare il server
    // di un torneo che nessuno sta guardando.
    osservaVisibilita: function (riferimentoDotNet) {
        const gestore = () => {
            riferimentoDotNet.invokeMethodAsync(
                'CambioVisibilita', document.visibilityState === 'visible');
        };

        document.addEventListener('visibilitychange', gestore);

        // Restituisce la funzione di pulizia tramite un id, cosi' la pagina
        // puo' sganciare il listener quando viene chiusa.
        window.fitab._gestori = window.fitab._gestori || {};
        const id = 'v' + Date.now() + Math.random().toString(36).slice(2, 7);
        window.fitab._gestori[id] = gestore;
        return id;
    },

    dimenticaVisibilita: function (id) {
        const gestori = window.fitab._gestori || {};
        if (gestori[id]) {
            document.removeEventListener('visibilitychange', gestori[id]);
            delete gestori[id];
        }
    }
};

// Tema scelto dall'utente. Il CSS reagisce all'attributo data-tema su <html>:
// assente = si segue il sistema.
window.fitab.impostaTema = function (tema) {
    const radice = document.documentElement;
    if (tema === 'chiaro' || tema === 'scuro') {
        radice.setAttribute('data-tema', tema);
    } else {
        radice.removeAttribute('data-tema');
    }
};

// Solo per la versione web: apre un collegamento esterno. Le pagine http(s) in
// una nuova scheda, senza dare alla pagina aperta un riferimento alla nostra
// (noopener); tel: e mailto: nella scheda corrente, che li passa al sistema.
window.fitab.apri = function (url) {
    if (typeof url !== 'string') return;
    if (/^https?:\/\//i.test(url)) {
        window.open(url, '_blank', 'noopener,noreferrer');
    } else if (/^(tel|mailto):/i.test(url)) {
        window.location.href = url;
    }
};

// Solo per la versione web: toglie dal localStorage le voci con un prefisso
// (la cache dei dati), quando lo spazio finisce.
window.fitab.svuotaArchivio = function (prefisso) {
    Object.keys(localStorage)
        .filter(function (k) { return k.indexOf(prefisso) === 0; })
        .forEach(function (k) { localStorage.removeItem(k); });
};

// Porta in vista l'elemento attivo di una striscia orizzontale (turni, gironi):
// su un telefono stretto il turno scelto puo' stare fuori schermo a destra.
window.fitab.mostraAttivo = function (selettore) {
    document.querySelectorAll(selettore).forEach(function (e) {
        const striscia = e.parentElement;
        if (!striscia) return;
        const sinistra = e.offsetLeft - (striscia.clientWidth - e.offsetWidth) / 2;
        striscia.scrollTo({ left: Math.max(0, sinistra), behavior: 'smooth' });
    });
};
