'use client';

import {
  useActionState,
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  useTransition,
  type FormEvent,
} from 'react';
import { loadStripe } from '@stripe/stripe-js';
import { CardElement, Elements, useElements, useStripe } from '@stripe/react-stripe-js';

import {
  createCardSetupAction,
  placeOrderAction,
  quoteOrderAction,
  type PlaceOrderState,
  type QuoteResult,
} from '@/app/checkout/actions';
import { DEFAULT_COUNTRY, type CountryOption } from '@/lib/orders/countries';
import type { CheckoutErrors } from '@/lib/orders/checkout';
import { cardErrorMessage } from '@/lib/orders/card-error';
import { useI18n } from '@/lib/i18n/client';

const INITIAL: PlaceOrderState = { ok: false, message: '', errors: {} };

export interface CheckoutDefaults {
  customerName: string;
  customerEmail: string;
  idempotencyKey: string;
}

export interface CheckoutLine {
  productId: string;
  productName: string;
  quantity: number;
  price: number;
  currency?: string | null;
}

function FieldError({ message }: { message?: string }) {
  if (!message) return null;
  return (
    <p className="field-error" role="alert" style={{ margin: 0 }}>
      {message}
    </p>
  );
}

/**
 * Checkout form, as a Client Component.
 *
 * One submission, one idempotency key: the key arrives as a prop minted by the
 * page (one per page load) and rides in a hidden field, so retrying the same
 * logical order reuses it instead of creating a second order. Items and totals
 * are DISPLAY ONLY — the action re-reads the basket server-side.
 *
 * Payment: the card field is a Stripe Elements iframe. On submit the server
 * creates a SetupIntent and the browser confirms it with `confirmCardSetup`,
 * which shows the bank's 3-D Secure challenge while the customer is still here.
 * Only the resulting opaque `pm_` id is posted with the form, so card data never
 * reaches this app (PCI SAQ A). The fulfilment saga charges that saved payment
 * method off-session after the grace period; because it was set up with
 * authentication, the bank does not ask for 3-D Secure again.
 */
export function CheckoutForm({
  stripePublishableKey,
  ...props
}: {
  lines: CheckoutLine[];
  totalPrice: number;
  currency?: string | null;
  defaults: CheckoutDefaults;
  /** From the server: browsers spell some names differently, which breaks hydration. */
  countries: CountryOption[];
  stripePublishableKey: string | null;
}) {
  const { locale, t } = useI18n();

  // loadStripe must run once per key, not on every render.
  const stripePromise = useMemo(
    () => (stripePublishableKey ? loadStripe(stripePublishableKey) : null),
    [stripePublishableKey],
  );

  if (!stripePromise) {
    return (
      <section className="notice" role="status">
        <strong>{t.checkout.noPayments}</strong>
        <p style={{ margin: 0 }}>{t.checkout.noPaymentsBody}</p>
      </section>
    );
  }

  return (
    // Stripe has no Georgian texts, so a Georgian page takes the browser's language.
    <Elements stripe={stripePromise} options={{ locale: locale === 'en' ? 'en' : 'auto' }}>
      <CheckoutFormInner {...props} />
    </Elements>
  );
}

function CheckoutFormInner({
  lines,
  totalPrice,
  currency,
  defaults,
  countries,
}: {
  lines: CheckoutLine[];
  totalPrice: number;
  currency?: string | null;
  defaults: CheckoutDefaults;
  countries: CountryOption[];
}) {
  const { t, money } = useI18n();
  const [state, action, pending] = useActionState(placeOrderAction, INITIAL);
  const [, startTransition] = useTransition();
  const [sameAsBilling, setSameAsBilling] = useState(true);
  const [tokenizing, setTokenizing] = useState(false);
  const [cardError, setCardError] = useState<string | null>(null);
  const stripe = useStripe();
  const elements = useElements();

  const [quoteResult, setQuoteResult] = useState<QuoteResult | null>(null);
  const formRef = useRef<HTMLFormElement>(null);
  const latestQuote = useRef(0);
  const quote = quoteResult?.ok ? quoteResult.quote : null;

  const busy = pending || tokenizing;

  /** The country and the coupon change the price; nothing else in the form does. */
  const quoteFailed = t.checkout.quoteFailed;
  const refreshQuote = useCallback(async () => {
    if (!formRef.current) return;
    const form = new FormData(formRef.current);
    const request = ++latestQuote.current;
    setQuoteResult(null);

    const result = await quoteOrderAction(
      String(form.get('shipping.country') ?? ''),
      String(form.get('couponCode') ?? '').trim(),
    ).catch((): QuoteResult => ({ ok: false, message: quoteFailed }));

    // A slow answer for an earlier country must not replace the current one.
    if (request === latestQuote.current) setQuoteResult(result);
  }, [quoteFailed]);

  useEffect(() => {
    void refreshQuote();
  }, [refreshQuote]);

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    // Read the form before any await: the event is not usable afterwards.
    const formData = new FormData(event.currentTarget);

    const card = elements?.getElement(CardElement);
    if (!stripe || !card) {
      setCardError(t.checkout.formLoading);
      return;
    }

    setCardError(null);
    setTokenizing(true);
    const billingName = String(
      formData.get(sameAsBilling ? 'shipping.recipientName' : 'billing.recipientName') ??
        formData.get('customerName') ??
        '',
    ).trim();
    const setup = await createCardSetupAction();
    if (!setup.ok) {
      setTokenizing(false);
      setCardError(setup.message);
      return;
    }

    const { setupIntent, error } = await stripe.confirmCardSetup(setup.clientSecret, {
      payment_method: {
        card,
        billing_details: {
          name: billingName || undefined,
          email: String(formData.get('customerEmail') ?? '').trim() || undefined,
        },
      },
    });
    setTokenizing(false);

    const paymentMethodId =
      typeof setupIntent?.payment_method === 'string'
        ? setupIntent.payment_method
        : setupIntent?.payment_method?.id;

    if (error || setupIntent?.status !== 'succeeded' || !paymentMethodId) {
      setCardError(cardErrorMessage(error, t));
      return;
    }

    formData.set('paymentMethodId', paymentMethodId);
    startTransition(() => action(formData));
  }

  const errors: CheckoutErrors = state.errors;

  return (
    <form
      ref={formRef}
      onSubmit={handleSubmit}
      onChange={(event) => {
        if ((event.target as HTMLElement).id === 'shipping-country') void refreshQuote();
      }}
      className="stack"
    >
      <input type="hidden" name="expectedTotal" value={quote?.totalAmount ?? ''} />
      <input type="hidden" name="idempotencyKey" value={defaults.idempotencyKey} />

      <fieldset className="panel stack" disabled={busy}>
        <legend className="heading-minor">{t.checkout.contact}</legend>
        <div className="field">
          <label className="field-label" htmlFor="checkout-name">
            {t.checkout.fullName}
          </label>
          <input
            id="checkout-name"
            name="customerName"
            type="text"
            defaultValue={defaults.customerName}
            required
            autoComplete="name"
          />
          <FieldError message={errors.customerName} />
        </div>
        <div className="field">
          <label className="field-label" htmlFor="checkout-email">
            {t.checkout.email}
          </label>
          <input
            id="checkout-email"
            name="customerEmail"
            type="email"
            defaultValue={defaults.customerEmail}
            required
            autoComplete="email"
          />
          <FieldError message={errors.customerEmail} />
        </div>
      </fieldset>

      <fieldset className="panel stack" disabled={busy}>
        <legend className="heading-minor">{t.checkout.shippingAddress}</legend>
        <AddressFields prefix="shipping" countries={countries} errors={errors} />
      </fieldset>

      <fieldset className="panel stack" disabled={busy}>
        <legend className="heading-minor">{t.checkout.billingAddress}</legend>
        <label className="row" style={{ gap: '0.5rem' }}>
          <input
            type="checkbox"
            name="sameAsBilling"
            checked={sameAsBilling}
            onChange={(event) => setSameAsBilling(event.target.checked)}
          />
          <span>{t.checkout.sameAsShipping}</span>
        </label>
        {sameAsBilling ? null : <AddressFields prefix="billing" countries={countries} errors={errors} />}
      </fieldset>

      <fieldset className="panel stack" disabled={busy}>
        <legend className="heading-minor">{t.checkout.discount}</legend>
        <div className="field">
          <label className="field-label" htmlFor="checkout-coupon">
            {t.checkout.coupon}
          </label>
          <input
            id="checkout-coupon"
            name="couponCode"
            type="text"
            autoComplete="off"
            onBlur={() => void refreshQuote()}
          />
          <FieldError message={errors.couponCode} />
        </div>
      </fieldset>

      <fieldset className="panel stack" disabled={busy}>
        <legend className="heading-minor">{t.checkout.payment}</legend>
        <div className="field">
          <label className="field-label" htmlFor="checkout-card">
            {t.checkout.card}
          </label>
          <div id="checkout-card" className="input" style={{ padding: '0.75rem' }}>
            <CardElement options={{ hidePostalCode: true, disabled: busy }} />
          </div>
          <FieldError message={cardError ?? undefined} />
          <p className="field-label" style={{ margin: 0 }}>
            {t.checkout.chargeNote}
          </p>
        </div>
      </fieldset>

      <section className="basket__summary panel stack" aria-label={t.checkout.summary}>
        <h2 className="heading-minor" style={{ margin: 0 }}>
          {t.checkout.summary}
        </h2>
        <ul style={{ margin: 0, paddingLeft: '1.25rem' }}>
          {lines.map((line) => (
            <li key={line.productId}>
              {line.productName} × {line.quantity} —{' '}
              {money(line.price * line.quantity, line.currency ?? currency)}
            </li>
          ))}
        </ul>
        <QuoteSummary result={quoteResult} subtotal={totalPrice} />
        <p style={{ margin: 0 }}>
          {t.checkout.accept.before}
          <a href="/legal/terms">{t.checkout.accept.link}</a>
          {t.checkout.accept.after} {t.checkout.returns.before}
          <a href="/legal/returns">{t.checkout.returns.link}</a>
          {t.checkout.returns.after}
        </p>
        {state.message ? (
          <p className="notice" role="status" style={{ margin: 0 }}>
            {state.message}
          </p>
        ) : null}
        <button className="btn" type="submit" disabled={busy || !quote}>
          {tokenizing ? t.checkout.verifying : pending ? t.checkout.placing : t.checkout.place}
        </button>
      </section>
    </form>
  );
}

function QuoteSummary({ result, subtotal }: { result: QuoteResult | null; subtotal: number }) {
  const { t, money: format } = useI18n();
  if (!result) return <p role="status">{t.checkout.calculating}</p>;
  if (!result.ok) {
    return (
      <p className="notice" role="status">
        {result.message}
      </p>
    );
  }

  const { quote } = result;
  const money = (amount: number) => format(amount, quote.currency);
  return (
    <dl className="stack" style={{ gap: '0.5rem', margin: 0 }}>
      <SummaryRow label={t.checkout.subtotal} value={money(subtotal)} />
      {quote.discountAmount > 0 ? (
        <SummaryRow label={t.checkout.discount} value={`−${money(quote.discountAmount)}`} />
      ) : null}
      <SummaryRow
        label={t.checkout.delivery}
        value={quote.shippingAmount > 0 ? money(quote.shippingAmount) : t.checkout.free}
      />
      <div className="row" style={{ justifyContent: 'space-between' }}>
        <dt className="heading-minor">{t.checkout.total}</dt>
        <dd className="basket__total figure" style={{ margin: 0 }}>
          {money(quote.totalAmount)}
        </dd>
      </div>
      {quote.taxAmount > 0 ? (
        <SummaryRow label={t.checkout.vatPart} value={money(quote.taxAmount)} />
      ) : null}
    </dl>
  );
}

function SummaryRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="row" style={{ justifyContent: 'space-between' }}>
      <dt>{label}</dt>
      <dd className="figure" style={{ margin: 0 }}>
        {value}
      </dd>
    </div>
  );
}

function AddressFields({
  prefix,
  countries,
  errors,
}: {
  prefix: 'shipping' | 'billing';
  countries: CountryOption[];
    errors: CheckoutErrors;
}) {
  const { t } = useI18n();
  const at = (name: 'recipientName' | 'street' | 'city' | 'state' | 'postalCode' | 'country' | 'phone') =>
    errors[`${prefix}.${name}`];

  return (
    <>
      <div className="field">
        <label className="field-label" htmlFor={`${prefix}-recipient`}>
          {t.checkout.recipient}
        </label>
        <input
          id={`${prefix}-recipient`}
          name={`${prefix}.recipientName`}
          type="text"
          required
          autoComplete={prefix === 'shipping' ? 'shipping name' : 'billing name'}
        />
        <FieldError message={at('recipientName')} />
      </div>
      <div className="field">
        <label className="field-label" htmlFor={`${prefix}-street`}>
          {t.checkout.street}
        </label>
        <input
          id={`${prefix}-street`}
          name={`${prefix}.street`}
          type="text"
          required
          autoComplete="street-address"
        />
        <FieldError message={at('street')} />
      </div>
      <div className="row" style={{ gap: '1rem' }}>
        <div className="field">
          <label className="field-label" htmlFor={`${prefix}-city`}>
            {t.checkout.city}
          </label>
          <input id={`${prefix}-city`} name={`${prefix}.city`} type="text" required />
          <FieldError message={at('city')} />
        </div>
        <div className="field">
          <label className="field-label" htmlFor={`${prefix}-postal`}>
            {t.checkout.postalCode}
          </label>
          <input id={`${prefix}-postal`} name={`${prefix}.postalCode`} type="text" />
          <FieldError message={at('postalCode')} />
        </div>
      </div>
      <div className="row" style={{ gap: '1rem' }}>
        <div className="field">
          <label className="field-label" htmlFor={`${prefix}-state`}>
            {t.checkout.state}
          </label>
          <input id={`${prefix}-state`} name={`${prefix}.state`} type="text" />
          <FieldError message={at('state')} />
        </div>
        <div className="field">
          <label className="field-label" htmlFor={`${prefix}-country`}>
            {t.checkout.country}
          </label>
          <select
            id={`${prefix}-country`}
            name={`${prefix}.country`}
            required
            defaultValue={DEFAULT_COUNTRY}
            autoComplete={prefix === 'shipping' ? 'shipping country' : 'billing country'}
          >
            {countries.map((country) => (
              <option key={country.code} value={country.code}>
                {country.name}
              </option>
            ))}
          </select>
          <FieldError message={at('country')} />
        </div>
      </div>
      {prefix === 'shipping' ? (
        <div className="field">
          <label className="field-label" htmlFor="shipping-phone">
            {t.checkout.phone}
          </label>
          <input id="shipping-phone" name="shipping.phone" type="tel" autoComplete="tel" />
          <FieldError message={at('phone')} />
        </div>
      ) : null}
    </>
  );
}
