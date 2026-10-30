const calendar = new Intl.DateTimeFormat('tr-TR', { day: '2-digit', month: '2-digit', year: 'numeric' });
export function calendarDate(value) {
    const date = value instanceof Date ? value : new Date(value);
    const parts = Object.fromEntries(calendar.formatToParts(date).map(part => [part.type, part.value]));
    return `${parts.day}/${parts.month}/${parts.year}`;
}
export function dateTime(value, seconds = true) {
    const date = value instanceof Date ? value : new Date(value);
    return `${calendarDate(date)} ${date.toLocaleTimeString('tr-TR', { hour: '2-digit', minute: '2-digit', second: seconds ? '2-digit' : undefined })}`;
}
