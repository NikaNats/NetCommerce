import type { Metadata } from 'next';
import { notFound } from 'next/navigation';

import { getProductById } from '@/lib/api/catalog.server';
import { isProductId } from '@/lib/catalog/products';
import { productMetadata, renderProductPage } from '@/components/catalog/product-page';
import { getI18n } from '@/lib/i18n/server';

interface PageProps {
  params: Promise<{ id: string }>;
}

export async function generateMetadata({ params }: PageProps): Promise<Metadata> {
  const { id } = await params;
  if (!isProductId(id)) return { title: (await getI18n()).t.notFound.short };
  return productMetadata(() => getProductById(id));
}

/**
 * Product detail addressed by GUID: /products/id/{id}
 *
 * productHref falls back to this route when a product has no slug. A malformed id
 * is a 404 here and never reaches the API.
 */
export default async function ProductByIdPage({ params }: PageProps) {
  const { id } = await params;
  if (!isProductId(id)) notFound();
  return renderProductPage(() => getProductById(id));
}
