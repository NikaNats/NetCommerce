import type { Metadata } from 'next';

import { button } from '@/components/ui/button';
import { safeReturnTo } from '@/lib/auth/return-to';
import { getI18n } from '@/lib/i18n/server';
import { firstParam, type SearchParams } from '@/lib/navigation/search-params';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.secondFactor.title, robots: { index: false } };
}

/**
 * Where an administrator lands whose sign-in did not include a one-time code: the first
 * sign-in only sets the code up, and an older session may predate it.
 */
export default async function SecondFactorPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  const { t } = await getI18n();
  const returnTo = safeReturnTo(firstParam((await searchParams).returnTo) ?? null) ?? '/admin/orders';

  return (
    <main id="main" className="container-page container-text page stack">
      <h1>{t.secondFactor.title}</h1>
      <p>{t.secondFactor.body}</p>
      <div>
        <a className={button()} href={`/login?${new URLSearchParams({ again: '1', returnTo })}`} rel="nofollow">
          {t.common.signIn}
        </a>
      </div>
    </main>
  );
}
