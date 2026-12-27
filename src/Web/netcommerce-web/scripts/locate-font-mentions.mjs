// Print every Roboto/Arial/Inter mention in a fetched page or stylesheet, with context.
export function reportFontMentions(name, text) {
  console.log(`\n=== ${name} (${text.length} bytes) ===`);

  for (const term of ['Roboto', 'Arial', 'Inter']) {
    let idx = text.indexOf(term);
    let n = 0;
    while (idx !== -1 && n < 5) {
      const start = Math.max(0, idx - 90);
      const end = Math.min(text.length, idx + term.length + 60);
      console.log(`  [${term}] …${text.slice(start, end).replace(/\s+/g, ' ')}…`);
      idx = text.indexOf(term, idx + 1);
      n += 1;
    }
    if (n === 0) console.log(`  [${term}] not present`);
  }
}
