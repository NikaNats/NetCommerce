'use client';

import { useEffect, useRef, type ReactNode } from 'react';

/**
 * A menu under its button. It is a native <details>, so it opens without JavaScript; this adds
 * what a menu is expected to do: close on Escape, on a click elsewhere and after a choice.
 */
export function DetailsMenu({
  summary,
  summaryClassName,
  children,
}: {
  summary: ReactNode;
  summaryClassName: string;
  children: ReactNode;
}) {
  const details = useRef<HTMLDetailsElement>(null);

  useEffect(() => {
    const close = (returnFocus: boolean) => {
      if (!details.current?.open) return;
      details.current.open = false;
      if (returnFocus) details.current.querySelector('summary')?.focus();
    };
    const onPointerDown = (event: PointerEvent) => {
      if (!details.current?.contains(event.target as Node)) close(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') close(true);
    };
    document.addEventListener('pointerdown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, []);

  return (
    <details
      ref={details}
      className="relative"
      onClick={(event) => {
        if ((event.target as Element).closest('a') && details.current) details.current.open = false;
      }}
      onBlur={(event) => {
        // Tabbing past the last entry leaves the menu.
        if (event.relatedTarget && !details.current?.contains(event.relatedTarget) && details.current)
          details.current.open = false;
      }}
    >
      <summary className={summaryClassName}>{summary}</summary>
      {children}
    </details>
  );
}
