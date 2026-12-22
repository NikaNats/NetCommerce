import { stockState, type StockDto } from '@/lib/inventory/stock';
import { getI18n } from '@/lib/i18n/server';

/**
 * Availability badge for a product detail page.
 *
 * Presentational only: the caller fetches the record (getStockByProductId)
 * and owns the buy gate — this component turns one StockState into words.
 * `unknown` renders nothing rather than a hedge ("availability unknown" next
 * to a buy button helps nobody); `out-of-stock` explains why no form follows.
 */
export async function StockBadge({ stock }: { stock: StockDto | null }) {
  const { t } = await getI18n();

  switch (stockState(stock)) {
    case 'unknown':
      return null;
    case 'in-stock':
      return (
        <p className="field-label" role="status" style={{ margin: 0 }}>
          {t.product.inStock}
        </p>
      );
    case 'low-stock':
      return (
        <p className="field-label" role="status" style={{ margin: 0 }}>
          {t.product.lowStock}
          {stock && stock.availableQuantity > 0 ? (
            <>
              {': '}
              <span className="figure">{t.product.onlyLeft(stock.availableQuantity)}</span>
            </>
          ) : null}
        </p>
      );
    case 'out-of-stock':
      return (
        <p className="notice" role="status" style={{ margin: 0 }}>
          <strong>{t.product.outOfStock}</strong>
          <span style={{ display: 'block' }}>
            {t.product.outOfStockBody}
          </span>
        </p>
      );
  }
}
