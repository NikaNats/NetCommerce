import type { Metadata } from 'next';
import Link from 'next/link';
import type { Route } from 'next';

export const metadata: Metadata = {
  title: { default: 'Shop administration', template: '%s · Shop administration' },
  robots: { index: false },
};

/**
 * Navigation only. Each page checks the role itself, because Next does not re-run a
 * layout when moving between the pages under it.
 */
export default function AdminLayout({ children }: { children: React.ReactNode }) {
  return (
    <>
      <nav className="masthead__nav rail--full" aria-label="Shop administration">
        <Link href={'/admin/orders' as Route}>Orders</Link>
        <Link href={'/admin/products' as Route}>Products</Link>
        <Link href={'/admin/categories' as Route}>Categories</Link>
      </nav>
      {children}
    </>
  );
}
