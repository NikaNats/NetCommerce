import { getTurnover } from '@/lib/admin/shop.server';
import { getI18n } from '@/lib/i18n/server';

/** Sales of the last twelve months, with a warning when the shop nears the VAT registration limit. */
export async function VatTurnover() {
  const { t, money } = await getI18n();
  const turnover = await getTurnover().catch((cause: unknown) => {
    console.error('[admin] turnover could not be read', cause);
    return null;
  });
  if (!turnover) return null;

  const { amount, currency, vatRegistered, warningAmount, registrationAmount } = turnover;
  const limit = money(registrationAmount, currency);
  return (
    <section className="stack" style={{ gap: '0.5rem' }}>
      <p className="figure" style={{ margin: 0 }}>
        {t.admin.turnover(money(amount, currency))}
      </p>
      {vatRegistered || amount < warningAmount ? null : (
        <p className="notice" role="alert" style={{ margin: 0 }}>
          {amount > registrationAmount ? t.admin.vatOverdue(limit) : t.admin.vatSoon(limit)}
        </p>
      )}
    </section>
  );
}
