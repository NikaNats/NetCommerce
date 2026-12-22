import type { Metadata } from 'next';

import { getCategories, searchProducts } from '@/lib/api/catalog.server';
import { browsableCategories, isCategoryId } from '@/lib/catalog/categories';
import { firstParam, pageNumber, type SearchParams } from '@/lib/navigation/search-params';
import { ProductGrid } from '@/components/catalog/product-card';
import { Pager } from '@/components/pager';
import type {
  PaginatedResponse,
  PaginationMetadata,
  ProductListItem,
} from '@/lib/catalog/products';
import { getI18n } from '@/lib/i18n/server';
import { getShop } from '@/lib/shop/shop.server';

export async function generateMetadata(): Promise<Metadata> {
  const { t } = await getI18n();
  return { title: t.catalog.title, description: t.meta.catalog };
}

/**
 * Catalog index.
 *
 * AllowAnonymous on the server, so this renders for signed-out visitors — the
 * catalog is browsable without a session. Only the basket and checkout need one.
 *
 * Search and paging are read from the query string so the view is shareable and
 * survives a refresh. The page stays dynamic because it reads searchParams.
 */
export default async function CatalogPage({
  searchParams,
}: {
  searchParams: Promise<SearchParams>;
}) {
  const { t } = await getI18n();
  const params = await searchParams;

  const searchTerm = firstParam(params.q)?.trim() || undefined;
  const page = pageNumber(params.page);

  // Query-string input is attacker-shaped: only a well-formed UUID reaches the
  // API, anything else degrades to the unfiltered catalog.
  const rawCategoryId = firstParam(params.categoryId)?.trim() || undefined;
  const categoryId =
    rawCategoryId && isCategoryId(rawCategoryId) ? rawCategoryId : undefined;

  // The filter list is best-effort: a categories outage must not take down the
  // catalog — the dropdown simply renders without options. Both reads fire
  // together: sequential awaits would stack two full API timeouts when the
  // backend hangs instead of one.
  const [categories, productsResult] = await Promise.all([
    getCategories()
      .then((all) => browsableCategories(all))
      .catch(() => []),
    searchProducts({ searchTerm, categoryId, page }).then(
      (payload) => ({ ok: true as const, payload }),
      (cause: unknown) => ({ ok: false as const, cause }),
    ),
  ]);

  let payload: PaginatedResponse<ProductListItem> | null = null;

  if (productsResult.ok) {
    payload = productsResult.payload;
  } else {
    console.error('[catalog] products could not be read', productsResult.cause);
  }

  const pagination = payload?.pagination;
  const pageHref = (target: number) => {
    const query = new URLSearchParams();
    if (searchTerm) query.set('q', searchTerm);
    if (categoryId) query.set('categoryId', categoryId);
    query.set('page', String(target));
    return `/catalog?${query.toString()}`;
  };

  return (
    <main id="main" className="stack rail">
      <header className="stack" style={{ gap: '0.75rem' }}>
        <h1 className="heading-major">{t.catalog.title}</h1>
        <p className="lede">
          {t.catalog.lede} {(await getShop())?.vatRegistered ? t.common.vatIncluded : null}
        </p>
      </header>

      {/* GET form: a plain submit keeps this working without JavaScript. */}
      <form className="searchbar" method="get" action="/catalog" role="search">
        <label className="field-label" htmlFor="catalog-q">
          {t.common.search}
        </label>
        <input
          id="catalog-q"
          className="searchbar__input"
          type="search"
          name="q"
          defaultValue={searchTerm ?? ''}
          placeholder={t.catalog.searchPlaceholder}
          autoComplete="off"
        />
        {categories.length > 0 ? (
          <>
            <label className="field-label" htmlFor="catalog-category">
              {t.catalog.category}
            </label>
            <select
              id="catalog-category"
              className="searchbar__input"
              name="categoryId"
              defaultValue={categoryId ?? ''}
            >
              <option value="">{t.catalog.allCategories}</option>
              {categories.map((category) => (
                <option key={category.id} value={category.id}>
                  {category.name}
                </option>
              ))}
            </select>
          </>
        ) : null}
        <button className="btn" type="submit">
          {t.common.search}
        </button>
      </form>

      {payload ? null : (
        <section className="notice" role="status">
          <strong>{t.catalog.unavailable}</strong>
          <p style={{ margin: 0 }}>
            {t.catalog.unavailableBody}
          </p>
        </section>
      )}

      {payload && pagination ? (
        <CatalogResults
          products={payload.items}
          pagination={pagination}
          searchTerm={searchTerm}
          categoryName={categories.find((c) => c.id === categoryId)?.name}
          pageHref={pageHref}
        />
      ) : null}
    </main>
  );
}

/**
 * Rendered only when a payload exists, so `pagination` arrives as a required
 * prop. Keeping it in its own component is what makes that guarantee real:
 * inline, `payload?.pagination` left every field "possibly undefined" because
 * the optional chain does not narrow through the enclosing JSX branch.
 */
async function CatalogResults({
  products,
  pagination,
  searchTerm,
  categoryName,
  pageHref,
}: {
  products: ProductListItem[];
  pagination: PaginationMetadata;
  searchTerm?: string;
  categoryName?: string;
  pageHref: (page: number) => string;
}) {
  const { t } = await getI18n();

  return (
    <>
      <p className="figure" role="status">
        {t.catalog.summary({
          total: pagination.totalCount,
          search: searchTerm,
          category: categoryName,
          page: pagination.page,
          pages: Math.max(1, pagination.totalPages),
        })}
      </p>

      <ProductGrid products={products} />

      <Pager pagination={pagination} hrefFor={pageHref} label={t.catalog.pages} />
    </>
  );
}
