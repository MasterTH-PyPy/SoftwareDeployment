// Chunked, resumable file upload for the admin interface. The file bytes travel
// over plain HTTPS requests to /admin-api/uploads, not through the Blazor circuit.
// The upload id is remembered per file (name + size + modified date) in
// localStorage, so selecting the same file again after a reload or a dropped
// connection continues where the previous attempt stopped.
(function () {
    const base = '/admin-api/uploads';
    const headers = { 'X-SD-Upload': '1' };
    const sleep = ms => new Promise(r => setTimeout(r, ms));
    const keyOf = f => 'sd-upload:' + f.name + ':' + f.size + ':' + f.lastModified;

    async function json(resp) {
        if (!resp.ok) {
            let text = '';
            try { text = await resp.text(); } catch { }
            throw new Error((text || ('HTTP ' + resp.status)).replace(/^"|"$/g, ''));
        }
        return resp.json();
    }

    window.sdChunkedUpload = {
        bind: function (input, dotnet) {
            input.addEventListener('change', () => {
                const f = input.files && input.files[0];
                dotnet.invokeMethodAsync('OnFileChosen', f ? f.name : null, f ? f.size : 0,
                    f ? !!localStorage.getItem(keyOf(f)) : false);
            });
        },

        clear: function (input) { try { input.value = ''; } catch { } },

        upload: async function (input, dotnet) {
            const f = input.files && input.files[0];
            if (!f) throw new Error('Keine Datei ausgewählt.');
            const key = keyOf(f);

            let id = localStorage.getItem(key), received = 0, chunk = 8 * 1024 * 1024;
            if (id) {
                const r = await fetch(base + '/' + id, { headers, credentials: 'same-origin' });
                if (r.ok) { const j = await r.json(); received = j.received; chunk = j.chunkSize; }
                else { id = null; localStorage.removeItem(key); }
            }
            if (!id) {
                const j = await json(await fetch(base, {
                    method: 'POST', credentials: 'same-origin',
                    headers: Object.assign({ 'Content-Type': 'application/json' }, headers),
                    body: JSON.stringify({ fileName: f.name, size: f.size })
                }));
                id = j.uploadId; chunk = j.chunkSize; received = 0;
                localStorage.setItem(key, id);
            }

            await dotnet.invokeMethodAsync('OnUploadProgress', received, f.size);
            while (received < f.size) {
                const end = Math.min(received + chunk, f.size);
                for (let attempt = 1; ; attempt++) {
                    try {
                        const r = await fetch(base + '/' + id + '?offset=' + received, {
                            method: 'PUT', credentials: 'same-origin',
                            headers: Object.assign({ 'Content-Type': 'application/octet-stream' }, headers),
                            body: f.slice(received, end)
                        });
                        if (r.status === 409) { received = (await r.json()).received; break; } // resync
                        if (r.status === 404) { localStorage.removeItem(key); throw new Error('Upload abgelaufen – bitte erneut starten.'); }
                        received = (await json(r)).received;
                        break;
                    } catch (e) {
                        if (attempt >= 6 || /abgelaufen/.test(e.message)) throw e;
                        await sleep(Math.min(30000, 1000 * Math.pow(2, attempt))); // network hiccup: retry
                    }
                }
                await dotnet.invokeMethodAsync('OnUploadProgress', received, f.size);
            }
            return id;
        },

        // Call after the server has taken over the upload (or it was discarded).
        forget: function (input) {
            const f = input.files && input.files[0];
            if (f) localStorage.removeItem(keyOf(f));
        },

        discard: async function (input) {
            const f = input.files && input.files[0];
            if (!f) return;
            const id = localStorage.getItem(keyOf(f));
            localStorage.removeItem(keyOf(f));
            if (id) { try { await fetch(base + '/' + id, { method: 'DELETE', headers, credentials: 'same-origin' }); } catch { } }
        }
    };
})();
