import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';
import { getI18n } from '@/lib/i18n/server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return {
    title: { default: t.admin.title, template: `%s · ${t.admin.title}` },
    robots: { index: false },
  };
}

/**
 * Navigation only. Each page checks the role itself, because Next does not re-run a
 * layout when moving between the pages under it.
 */
export default async function AdminLayout({ children }: { children: React.ReactNode }) {
  const { t } = await getI18n();

  return (
    <>
      <nav className="masthead__nav rail--full" aria-label={t.admin.title}>
        <Link href={'/admin/orders' as Route}>{t.admin.orders}</Link>
        <Link href={'/admin/products' as Route}>{t.admin.products}</Link>
        <Link href={'/admin/categories' as Route}>{t.admin.categories}</Link>
      </nav>
      {children}
    </>
  );
}
