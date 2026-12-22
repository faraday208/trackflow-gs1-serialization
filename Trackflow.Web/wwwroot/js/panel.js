// Small helpers the panel calls through JS interop.
window.trackflow = {
    // Height in pixels of the first row of the hierarchy; the stylesheet decides it, Virtualize has to agree.
    rowHeight: function (tree) {
        var row = tree && tree.querySelector ? tree.querySelector('.row') : null;
        return row ? row.getBoundingClientRect().height : 0;
    },

    // Moves the focus to the form field with this id (the first field that needs attention after a failed submit).
    focusById: function (id) {
        var element = document.getElementById(id);
        if (element) element.focus();
    },

    // After a user selection on a narrow screen the columns are stacked and the label sits below the tree: bring it into view.
    revealDetail: function () {
        if (!window.matchMedia('(max-width: 56.25em)').matches) return;
        var pane = document.querySelector('.detail-pane');
        if (!pane) return;
        var reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
        pane.scrollIntoView({ block: 'start', behavior: reduced ? 'auto' : 'smooth' });
    },

    // The visitor chose to browse without signing in; kept for the browser tab only. Storage can be blocked: then it is simply not remembered.
    isBrowsing: function () {
        try { return window.sessionStorage.getItem('trackflow.browsing') === '1'; } catch (e) { return false; }
    },

    setBrowsing: function () {
        try { window.sessionStorage.setItem('trackflow.browsing', '1'); } catch (e) { /* not remembered */ }
    }
};
