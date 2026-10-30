// Browser-local pair membership; each component releases its member on disposal.
const groups = new Map();
const headers = ['.market-toolbar', '.market-readout', '.market-indicator-readout', '.market-flow-readout'];
function alignHeaders(group) {
    if (group.frame != null) return;
    group.frame = requestAnimationFrame(() => {
        group.frame = null;
        const roots = [...group.roots.values()], rows = headers.map(selector => roots.map(root => root.querySelector(selector)).filter(Boolean));
        for (const row of rows) for (const node of row) node.style.removeProperty('min-height');
        if (roots.length < 2 || innerWidth < 1024 || document.fullscreenElement || roots.some(root => root.classList.contains('market-focus'))) return;
        const heights = rows.map(row => Math.max(...row.map(node => node.getBoundingClientRect().height)));
        rows.forEach((row, index) => { for (const node of row) node.style.minHeight = heights[index] + 'px'; });
    });
}
export function joinChartSync(key, receive, root) {
    let group = groups.get(key);
    if (!group) { group = { members: new Map(), roots: new Map(), leader: null, last: new Map(), frame: null }; group.resize = new ResizeObserver(() => alignHeaders(group)); groups.set(key, group); }
    const id = Symbol(); group.members.set(id, receive); group.leader ??= id;
    group.roots.set(id, root); for (const selector of headers) { const node = root.querySelector(selector); if (node) group.resize.observe(node); }
    const notifyMembers = () => { for (const member of group.members.values()) member('members', group.members.size); };
    notifyMembers();
    alignHeaders(group);
    for (const [type, value] of group.last) receive(type, value);
    return {
        lead() { group.leader = id; },
        get leader() { return group.leader === id; },
        send(type, value) {
            if (group.leader !== id || JSON.stringify(group.last.get(type)) === JSON.stringify(value)) return;
            group.last.set(type, value);
            for (const [other, member] of group.members) if (other !== id) member(type, value);
        },
        dispose() {
            for (const selector of headers) { const node = root.querySelector(selector); if (node) { group.resize.unobserve(node); node.style.removeProperty('min-height'); } }
            group.roots.delete(id);
            group.members.delete(id);
            if (!group.members.size) { group.resize.disconnect(); if (group.frame != null) cancelAnimationFrame(group.frame); groups.delete(key); return; }
            if (group.leader === id) {
                group.leader = group.members.keys().next().value;
                const replay = group.last.get('replay');
                if (replay) { const paused = { ...replay, playing: false }; group.last.set('replay', paused); for (const member of group.members.values()) member('replay', paused); }
            }
            notifyMembers();
            alignHeaders(group);
        }
    };
}
