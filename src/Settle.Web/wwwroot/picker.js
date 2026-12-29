// Browser-side help for CategoryPicker: layout work Blazor can't measure. Key defaults are
// cancelled by an inline handler on the picker's markup, so they hold even if this fails to load.

export function select(input) {
    input?.select();
}

export function reveal(id) {
    document.getElementById(id)?.scrollIntoView({ block: 'nearest' });
}

// Phones keep the list in the page flow (CSS), so only larger screens may open it upwards.
export function place(wrapper) {
    const input = wrapper?.querySelector('.picker-input');
    if (!input || !window.matchMedia('(min-width: 768px)').matches) return 'below';
    const box = input.getBoundingClientRect();
    const below = window.innerHeight - box.bottom;
    return below < 200 && box.top > below ? 'above' : 'below';
}
