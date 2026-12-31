'use client';

import { useEffect } from 'react';

import { Button, button } from '@/components/ui/button';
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
    <main id="main" className="container-page page">
      <section className="mx-auto grid max-w-md gap-4 py-10 md:py-16" role="alert" aria-labelledby="err-heading">
        <h1 id="err-heading" className="text-h3!">
          {t.errorPage.title}
        </h1>
        <p className="text-fg-2">{t.errorPage.body}</p>
        {error.digest ? (
          <p className="text-caption text-fg-3">
            {t.errorPage.reference}: <span className="mono">{error.digest}</span>
          </p>
        ) : null}
        <div className="row mt-2">
          <Button onClick={() => retry()}>{t.common.tryAgain}</Button>
          <a className={button({ variant: 'secondary' })} href="/">
            {t.common.toHome}
          </a>
        </div>
      </section>
    </main>
  );
}
