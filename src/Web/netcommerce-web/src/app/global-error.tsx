'use client';

import { useEffect } from 'react';

import { en } from '@/lib/i18n/messages/en';
import { ka } from '@/lib/i18n/messages/ka';

/**
 * Root error boundary.
 *
 * Replaces the entire document when it renders, so it MUST define its own
 * `<html>` and `<body>` — confirmed against the installed Next 16.3.8 docs
 * (01-getting-started/10-error-handling.md), which also use `retry` rather than
 * `reset`.
 *
 * Styled inline because the root stylesheet is reached through the layout this
 * boundary has just replaced, so a class-based rule may not apply. For the same
 * reason the visitor's language is unknown here, so the text is in both.
 */
export default function GlobalError({
  error,
  retry,
}: {
  error: Error & { digest?: string };
  retry: () => void;
}) {
  useEffect(() => {
    console.error('[render] root error', error);
  }, [error]);

  return (
    <html lang="ka">
      <body
        style={{
          margin: 0,
          minHeight: '100vh',
          display: 'grid',
          placeItems: 'center',
          background: '#ffffff',
          color: '#191919',
          fontFamily: "system-ui, 'Noto Sans Georgian', sans-serif",
        }}
      >
        <main style={{ maxWidth: '34rem', padding: '2rem' }}>
          <h1 style={{ fontSize: '1.5rem', lineHeight: 1.3, margin: '0 0 1rem' }}>
            {ka.errorPage.title}
          </h1>
          <p style={{ lineHeight: 1.6, margin: '0 0 1rem' }}>{ka.errorPage.body}</p>
          <p lang="en" style={{ lineHeight: 1.6, margin: '0 0 1rem' }}>
            {en.errorPage.title}. {en.errorPage.body}
          </p>

          {error.digest ? (
            <p
              style={{
                fontFamily: 'monospace',
                fontSize: '0.8125rem',
                margin: '0 0 1.5rem',
              }}
            >
              {ka.errorPage.reference} / {en.errorPage.reference}: {error.digest}
            </p>
          ) : null}

          <button
            type="button"
            onClick={() => retry()}
            style={{
              background: '#191919',
              color: '#ffffff',
              border: 'none',
              borderRadius: 8,
              minHeight: 44,
              padding: '0.6rem 1.1rem',
              font: 'inherit',
              cursor: 'pointer',
            }}
          >
            {ka.common.tryAgain} / {en.common.tryAgain}
          </button>
        </main>
      </body>
    </html>
  );
}