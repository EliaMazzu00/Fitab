// Registrazione del service worker (PWA). In un file a parte e non inline:
// la Content-Security-Policy del sito non ammette script inline.
if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('service-worker.js');
}
