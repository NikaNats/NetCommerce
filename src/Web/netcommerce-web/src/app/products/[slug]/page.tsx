import type { Metadata } from 'next';

import { getProductBySlug } from '@/lib/api/catalog.server';
import { productMetadata, renderProductPage } from '@/components/catalog/product-page';

interface PageProps {
  params: Promise<{ slug: string }>;
}

export async function generateMetadata({ params }: PageProps): Promise<Metadata> {
  const { slug } = await params;
  return productMetadata(() => getProductBySlug(slug));
}

/**
 * Product detail, addressed by slug: /products/{slug}
 *
 * AllowAnonymous on the server — a product page is browsable signed out. Only the
 * add-to-basket action requires a session.
 */
export default async function ProductPage({ params }: PageProps) {
  const { slug } = await params;
  return renderProductPage(() => getProductBySlug(slug));
}
