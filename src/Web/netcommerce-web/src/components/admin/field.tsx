import type { InputHTMLAttributes } from 'react';

/** Label plus input. Extra props go to the input. */
export function Field({
  label,
  name,
  ...input
}: { label: string; name: string } & InputHTMLAttributes<HTMLInputElement>) {
  return (
    <label className="field">
      <span className="field-label">{label}</span>
      <input name={name} {...input} />
    </label>
  );
}
