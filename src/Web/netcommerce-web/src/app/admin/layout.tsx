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
  const links = [
    { href: '/admin/orders', name: t.admin.orders },
    { href: '/admin/products', name: t.admin.products },
    { href: '/admin/categories', name: t.admin.categories },
  ];

  return (
    <>
      <nav className="border-b border-line-2 bg-subtle" aria-label={t.admin.title}>
        <ul className="container-page container-account flex gap-6 overflow-x-auto text-sm font-medium scrollbar-none">
          {links.map(({ href, name }) => (
            <li key={href}>
              <Link href={href as Route} className="flex min-h-12 items-center whitespace-nowrap text-fg-2 hover:text-fg">
                {name}
              </Link>
            </li>
          ))}
        </ul>
      </nav>
      {children}
    </>
  );
}
