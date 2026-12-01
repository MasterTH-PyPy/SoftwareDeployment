// Theme handling. Loaded synchronously in <head> so the saved theme is applied
// before first paint. Kept in a file (no inline script/handlers) so the
// Content-Security-Policy can forbid inline JavaScript.
(function () {
    try { document.documentElement.setAttribute('data-theme', localStorage.getItem('sd-theme') || 'dark'); } catch (e) { }

    window.toggleTheme = function () {
        var t = document.documentElement.getAttribute('data-theme') === 'light' ? 'dark' : 'light';
        document.documentElement.setAttribute('data-theme', t);
        try { localStorage.setItem('sd-theme', t); } catch (e) { }
    };

    // Delegated, so it keeps working after Blazor re-renders the layout.
    document.addEventListener('click', function (ev) {
        var el = ev.target && ev.target.closest ? ev.target.closest('[data-theme-toggle]') : null;
        if (el) { ev.preventDefault(); window.toggleTheme(); }
    });
})();
