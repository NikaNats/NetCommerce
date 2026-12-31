import type { ReactNode } from 'react';

const TONES = {
  gray: 'bg-muted text-fg-2',
  /** On a photo, whose background is the grey of the other one. */
  plain: 'bg-bg text-fg',
  green: 'bg-green-bg text-green',
  orange: 'bg-orange-bg text-orange',
  red: 'bg-red-bg text-red',
  blue: 'bg-blue-bg text-blue',
};

export function Badge({ tone = 'gray', children }: { tone?: keyof typeof TONES; children: ReactNode }) {
  return (
    <span className={`inline-flex items-center gap-1.5 rounded-xs px-2 py-0.5 text-badge ${TONES[tone]}`}>
      {children}
    </span>
  );
}
