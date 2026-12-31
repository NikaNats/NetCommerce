/**
 * Keeps the typed address for this tab, so that a reload, a trip to the basket or a failed
 * payment does not cost the shopper the form. The draft belongs to one account: another person
 * who signs in on the same computer does not see it.
 */
const KEY = 'nc_checkout';
const KEPT = /^shipping\./;

const accountOf = (form: HTMLFormElement) => String(new FormData(form).get('customerEmail') ?? '');

export function saveDraft(form: HTMLFormElement): void {
  const values = [...new FormData(form)].filter(([name]) => KEPT.test(name));
  try {
    sessionStorage.setItem(KEY, JSON.stringify({ account: accountOf(form), values }));
  } catch {
    // Without storage the form still works; it is only not remembered.
  }
}

export function restoreDraft(form: HTMLFormElement): void {
  try {
    const draft: unknown = JSON.parse(sessionStorage.getItem(KEY) ?? 'null');
    if (typeof draft !== 'object' || draft === null) return;
    const { account, values } = draft as { account: string; values: [string, string][] };
    if (account !== accountOf(form)) return;
    for (const [name, value] of values) {
      const field = form.elements.namedItem(name);
      if (field instanceof HTMLInputElement) field.value = value;
      if (field instanceof HTMLSelectElement && [...field.options].some((option) => option.value === value))
        field.value = value;
    }
  } catch {
    // A draft that cannot be read is no draft.
  }
}

export function forgetDraft(): void {
  try {
    sessionStorage.removeItem(KEY);
  } catch {
    // Nothing was kept.
  }
}
