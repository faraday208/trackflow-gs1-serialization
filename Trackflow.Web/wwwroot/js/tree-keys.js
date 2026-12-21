// The hierarchy handles its keys in C#; the browser must not also scroll the page for them.
document.addEventListener('keydown', function (event) {
    if (!event.target.closest || !event.target.closest('[role="tree"]')) return;
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    if (['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Home', 'End', ' ', 'Enter'].indexOf(event.key) !== -1) {
        event.preventDefault();
    }
});
