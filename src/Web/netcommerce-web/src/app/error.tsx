'use client';

import { useEffect } from 'react';
import { useI18n } from '@/lib/i18n/client';

/**
 * Route-level error boundary.
 *
 * ## Copy that is true whatever the cause
 *
 * In a production build React strips a server-thrown error as it crosses the
 * server/client boundary: what arrives here is a plain `Error` whose only own
 * property is `digest`, and `error.message` is React's generic text. So this
 * deliberately does NOT classify by `error.name`, `instanceof`, or message —
 * anything keyed on those is always true in dev and permanently false in prod.
 *
 * The `digest` IS reliable across that boundary (it is the server-side hash), so
 * it is surfaced verbatim as a support reference.
 */
export default function ErrorBoundary({
  error,
  retry,
}: {
  error: Error & { digest?: string };
  retry: () => void;
}) {
  const { t } = useI18n();

  useEffect(() => {
    // Server-side logging already happened where the error was thrown; this is
    // the browser-side breadcrumb tying it to the render that failed.
    console.error('[render] route error', error);
  }, [error]);

  return (
    <main id="main" className="stack rail">
      <section className="panel stack" role="alert" aria-labelledby="err-heading">
        <h1 id="err-heading" className="heading-major">
          {t.errorPage.title}
        </h1>
        <p style={{ margin: 0 }}>
          {t.errorPage.body}
        </p>

        {error.digest ? (
          <p className="figure" style={{ margin: 0 }}>
            {t.errorPage.reference}: <span className="figure">{error.digest}</span>
          </p>
        ) : null}

        <div className="row">
          <button className="btn" type="button" onClick={() => retry()}>
            {t.common.tryAgain}
          </button>
          <a className="btn btn--ghost" href="/">
            {t.common.toHome}
          </a>
        </div>
      </section>
    </main>
  );
}