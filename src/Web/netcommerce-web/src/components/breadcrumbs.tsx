import { ChevronRight } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';

import { JsonLd } from '@/components/json-ld';
import { getI18n } from '@/lib/i18n/server';
import { breadcrumbJsonLd } from '@/lib/seo/json-ld';

/** The way down to this page. The last step is the page itself. */
export async function Breadcrumbs({ steps }: { steps: { name: string; path: string }[] }) {
  const { t } = await getI18n();
  return (
    <nav aria-label={t.product.breadcrumb} className="text-caption text-fg-3">
      <JsonLd data={breadcrumbJsonLd(steps)} />
      <ol className="flex flex-wrap items-center gap-x-1.5 gap-y-1">
        {steps.map(({ name, path }, at) => (
          <li
            key={path}
            // On a phone the title right below says it, and a long name would take a second line.
            className={`flex min-w-0 items-center gap-1.5 ${at > 0 && at === steps.length - 1 ? 'max-sm:sr-only' : ''}`}
          >
            {at > 0 ? <ChevronRight size={14} strokeWidth={1.75} aria-hidden="true" className="shrink-0" /> : null}
            {at < steps.length - 1 ? (
              <Link href={path as Route} className="touch hover:text-fg hover:underline">
                {name}
              </Link>
            ) : (
              <span aria-current="page" className="text-fg-2">
                {name}
              </span>
            )}
          </li>
        ))}
      </ol>
    </nav>
  );
}
