/** The first page, the last page and those around the current one. Null marks a gap. */
export function pagesToShow(page: number, totalPages: number): (number | null)[] {
  const wanted = [1, page - 1, page, page + 1, totalPages].filter((shown) => shown >= 1 && shown <= totalPages);
  const shown: (number | null)[] = [];
  let last = 0;
  for (const next of [...new Set(wanted)].sort((a, b) => a - b)) {
    // A gap of one page is shown as that page: it takes the same room.
    if (next - last === 2) shown.push(next - 1);
    else if (next - last > 2) shown.push(null);
    shown.push(next);
    last = next;
  }
  return shown;
}
