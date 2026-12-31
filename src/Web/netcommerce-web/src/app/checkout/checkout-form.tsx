'use client';

import {
  useActionState,
  useCallback,
  useEffect,
  useRef,
  useState,
  useTransition,
  type FocusEvent,
  type FormEvent,
  type InputHTMLAttributes,
  type ReactNode,
} from 'react';
import { Lock } from 'lucide-react';
import Link from 'next/link';
import { loadStripe, type Stripe } from '@stripe/stripe-js';
import { CardElement, Elements, useElements, useStripe } from '@stripe/react-stripe-js';

import {
  createCardSetupAction,
  placeOrderAction,
  quoteOrderAction,
  type PlaceOrderState,
  type QuoteResult,
} from '@/app/checkout/actions';
import { restoreDraft, saveDraft } from '@/app/checkout/checkout-draft';
import { ProductImage } from '@/components/catalog/product-image';
import { Button } from '@/components/ui/button';
import type { Cart } from '@/lib/cart/cart';
import { DEFAULT_COUNTRY, type CountryOption } from '@/lib/orders/countries';
import {
  hasCheckoutErrors,
  readCheckoutForm,
  validateCheckoutInput,
  type CheckoutErrors,
} from '@/lib/orders/checkout';
import { formatPhone } from '@/lib/orders/phone';
import { cardErrorMessage } from '@/lib/orders/card-error';
import { useI18n } from '@/lib/i18n/client';

const INITIAL: PlaceOrderState = { ok: false, message: '', errors: {} };

export interface CheckoutDefaults {
  customerName: string;
  customerEmail: string;
  idempotencyKey: string;
}

const errorId = (field: string) => `${field}-error`;

/** Ties a field to its message, so that a screen reader reads both together. */
function errorProps(field: string, message?: string) {
  return message ? { 'aria-invalid': true, 'aria-describedby': errorId(field) } : {};
}

function FieldError({ field, message }: { field: string; message?: string }) {
  if (!message) return null;
  return (
    <p id={errorId(field)} className="field-error">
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
 * A field is checked when the shopper leaves it, with the same rules as on the server. What is
 * typed survives a reload of the tab (see checkout-draft.ts); card details never do.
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
  cart: Cart;
  defaults: CheckoutDefaults;
  /** Named by the server: browsers spell some names differently, which breaks hydration. */
  deliveryCountries: CountryOption[];
  billingCountries: CountryOption[];
  stripePublishableKey: string | null;
}) {
  const { locale, t } = useI18n();

  const [stripe, setStripe] = useState<Stripe | null>(null);
  const [blocked, setBlocked] = useState(false);
  useEffect(() => {
    if (!stripePublishableKey) return;
    loadStripe(stripePublishableKey).then(setStripe, (cause: unknown) => {
      // The network or a browser extension keeps Stripe out.
      console.warn('[checkout] Stripe could not be loaded', cause);
      setBlocked(true);
    });
  }, [stripePublishableKey]);

  if (!stripePublishableKey) {
    return (
      <p className="notice max-w-xl" role="alert">
        <strong>{t.checkout.noPayments}</strong>
        {t.checkout.noPaymentsBody}
      </p>
    );
  }

  return (
    // Stripe has no Georgian texts, so a Georgian page takes the browser's language.
    <Elements stripe={stripe} options={{ locale: locale === 'en' ? 'en' : 'auto' }}>
      <CheckoutFormInner {...props} cardBlocked={blocked} />
    </Elements>
  );
}

function CheckoutFormInner({
  cardBlocked,
  cart,
  defaults,
  deliveryCountries,
  billingCountries,
}: {
  cardBlocked: boolean;
  cart: Cart;
  defaults: CheckoutDefaults;
  deliveryCountries: CountryOption[];
  billingCountries: CountryOption[];
}) {
  const { t } = useI18n();
  const [state, action, pending] = useActionState(placeOrderAction, INITIAL);
  const [, startTransition] = useTransition();
  const [sameAsBilling, setSameAsBilling] = useState(true);
  const [tokenizing, setTokenizing] = useState(false);
  const [cardError, setCardError] = useState<string | null>(null);
  const [errors, setErrors] = useState<CheckoutErrors>({});
  const cardStyle = useCardStyle();
  const stripe = useStripe();
  const elements = useElements();

  const [quoteResult, setQuoteResult] = useState<QuoteResult | null>(null);
  const formRef = useRef<HTMLFormElement>(null);
  const latestQuote = useRef(0);
  /** The code behind the shown price. */
  const coupon = useRef('');
  const quote = quoteResult?.ok ? quoteResult.quote : null;

  const busy = pending || tokenizing;

  /** The country and the coupon change the price; nothing else in the form does. */
  const quoteFailed = t.checkout.quoteFailed;
  const refreshQuote = useCallback(async () => {
    if (!formRef.current) return;
    const form = new FormData(formRef.current);
    coupon.current = String(form.get('couponCode') ?? '').trim();
    const request = ++latestQuote.current;
    setQuoteResult(null);

    const result = await quoteOrderAction(
      String(form.get('shipping.country') ?? ''),
      coupon.current,
    ).catch((): QuoteResult => ({ ok: false, message: quoteFailed }));

    // A slow answer for an earlier country must not replace the current one.
    if (request === latestQuote.current) setQuoteResult(result);
  }, [quoteFailed]);

  useEffect(() => {
    // First what was typed before: the country decides the price.
    if (formRef.current) restoreDraft(formRef.current);
    void refreshQuote();
  }, [refreshQuote]);

  // What the server refused is shown like what the browser refuses.
  useEffect(() => {
    setErrors(state.errors);
    if (hasCheckoutErrors(state.errors)) focusFirstError();
  }, [state]);

  function focusFirstError() {
    // After the messages are in the page.
    requestAnimationFrame(() =>
      formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus(),
    );
  }

  /** Checks one field when it is left, or clears its message while it is being corrected. */
  function checkField(event: FocusEvent<HTMLFormElement> | FormEvent<HTMLFormElement>, now: boolean) {
    const { name, value } = event.target as HTMLInputElement;
    if (!name) return;
    const key = name as keyof CheckoutErrors;
    // Leaving an untouched field is not a mistake yet; submitting it is.
    const message =
      now && value ? validateCheckoutInput(readCheckoutForm(new FormData(formRef.current!)), t)[key] : undefined;
    setErrors((before) => (before[key] === message ? before : { ...before, [key]: message }));
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    // Read the form before any await: the event is not usable afterwards.
    const formData = new FormData(event.currentTarget);

    // Before the card: the bank must not be asked about an order that cannot be placed.
    const found = validateCheckoutInput(readCheckoutForm(formData), t);
    setErrors(found);
    if (hasCheckoutErrors(found)) {
      focusFirstError();
      return;
    }

    const card = elements?.getElement(CardElement);
    if (!stripe || !card) {
      setCardError(cardBlocked ? t.checkout.cardBlocked : t.checkout.formLoading);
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

  return (
    <form
      ref={formRef}
      noValidate
      onSubmit={handleSubmit}
      onBlur={(event) => {
        const input = event.target as unknown as HTMLInputElement;
        if (input.type === 'tel') input.value = formatPhone(input.value);
        checkField(event, true);
      }}
      onChange={(event) => {
        checkField(event, false);
        saveDraft(event.currentTarget);
        if ((event.target as HTMLElement).id === 'shipping-country') void refreshQuote();
      }}
      className="grid gap-10 lg:grid-cols-[1fr_23.5rem] lg:gap-16"
    >
      <input type="hidden" name="expectedTotal" value={quote?.totalAmount ?? ''} />
      <input type="hidden" name="idempotencyKey" value={defaults.idempotencyKey} />

      <div className="grid min-w-0 content-start gap-10">
        <Step title={t.checkout.contact} busy={busy}>
          <TextField
            label={t.checkout.fullName}
            name="customerName"
            error={errors.customerName}
            defaultValue={defaults.customerName}
            // The order and its emails always use the account, so an edit here would be lost.
            readOnly={defaults.customerName !== ''}
            required
            autoComplete="name"
          />
          <TextField
            label={t.checkout.email}
            name="customerEmail"
            type="email"
            error={errors.customerEmail}
            defaultValue={defaults.customerEmail}
            readOnly={defaults.customerEmail !== ''}
            required
            autoComplete="email"
          />
        </Step>

        <Step title={t.checkout.shippingAddress} busy={busy}>
          <AddressFields prefix="shipping" countries={deliveryCountries} errors={errors} />
        </Step>

        <Step title={t.checkout.payment} busy={busy}>
          <div className="field sm:col-span-2">
            <span className="field-label" id="checkout-card-label">
              {t.checkout.card}
            </span>
            <div
              role="group"
              aria-labelledby="checkout-card-label"
              className="input py-3.5!"
              {...errorProps('checkout-card', cardError ?? undefined)}
            >
              {cardBlocked ? <span className="text-red">{t.checkout.cardBlocked}</span> : null}
              <CardElement options={{ hidePostalCode: true, disabled: busy, style: cardStyle }} />
            </div>
            <FieldError field="checkout-card" message={cardError ?? undefined} />
            <p className="field-hint flex items-start gap-2">
              <Lock size={14} strokeWidth={1.75} aria-hidden="true" className="mt-0.5 shrink-0" />
              {t.checkout.secure}
            </p>
            <p className="field-hint">{t.checkout.chargeNote}</p>
          </div>
        </Step>

        <Step title={t.checkout.billingAddress} busy={busy}>
          <label className="flex min-h-11 items-center gap-3 sm:col-span-2">
            <input
              type="checkbox"
              name="sameAsBilling"
              checked={sameAsBilling}
              onChange={(event) => setSameAsBilling(event.target.checked)}
            />
            <span>{t.checkout.sameAsShipping}</span>
          </label>
          {sameAsBilling ? null : (
            <AddressFields prefix="billing" countries={billingCountries} errors={errors} />
          )}
        </Step>
      </div>

      <section
        className="grid min-w-0 content-start gap-5 rounded-xl bg-subtle p-5 md:p-6 lg:sticky lg:top-24 lg:self-start"
        aria-labelledby="checkout-summary"
      >
        <div className="flex items-baseline justify-between gap-4">
          <h2 id="checkout-summary" className="text-h4">
            {t.checkout.summary}
          </h2>
          <Link href="/basket" className="link touch text-caption">
            {t.checkout.editBasket}
          </Link>
        </div>
        <OrderLines cart={cart} />

        <fieldset disabled={busy} className="field border-t border-line-3 pt-5">
          <label className="field-label" htmlFor="checkout-coupon">
            {t.checkout.coupon}
          </label>
          <div className="flex gap-2">
            <input
              id="checkout-coupon"
              {...errorProps('checkout-coupon', errors.couponCode)}
              name="couponCode"
              type="text"
              autoComplete="off"
              onBlur={(event) => {
                if (event.target.value.trim() !== coupon.current) void refreshQuote();
              }}
            />
            <Button variant="secondary" size="lg" onClick={() => void refreshQuote()}>
              {t.checkout.applyCoupon}
            </Button>
          </div>
          <FieldError field="checkout-coupon" message={errors.couponCode} />
        </fieldset>

        <QuoteSummary result={quoteResult} subtotal={cart.subtotal} />

        {state.message ? (
          <p className="notice" data-tone="alert" role="alert">
            {state.message}
          </p>
        ) : null}
        <Button size="xl" type="submit" loading={busy} disabled={!quote}>
          {tokenizing ? t.checkout.verifying : pending ? t.checkout.placing : t.checkout.place}
        </Button>
        <p className="text-caption text-fg-2">
          {t.checkout.accept.before}
          <a className="link" href="/legal/terms" target="_blank">
            {t.checkout.accept.link}
          </a>
          {t.checkout.accept.after} {t.checkout.returns.before}
          <a className="link" href="/legal/returns" target="_blank">
            {t.checkout.returns.link}
          </a>
          {t.checkout.returns.after}
        </p>
      </section>
    </form>
  );
}

function OrderLines({ cart }: { cart: Cart }) {
  const { money } = useI18n();
  return (
    <ul className="grid gap-4">
      {cart.lines.map((line) => (
        <li key={line.productId} className="grid grid-cols-[3.5rem_1fr_auto] items-center gap-3 text-sm">
          <span className="relative block aspect-square overflow-hidden rounded-md bg-muted">
            <ProductImage src={line.imageUrl} alt="" sizes="56px" />
          </span>
          <span className="min-w-0">
            <span className="line-clamp-2">{line.name}</span>
            <span className="text-caption text-fg-3 tabular-nums">× {line.quantity}</span>
          </span>
          <span className="whitespace-nowrap tabular-nums">
            {money((Math.round(line.price * 100) * line.quantity) / 100, line.currency)}
          </span>
        </li>
      ))}
    </ul>
  );
}

function QuoteSummary({ result, subtotal }: { result: QuoteResult | null; subtotal: number }) {
  const { t, money: format } = useI18n();
  if (!result) {
    return (
      <p role="status" className="text-secondary text-fg-2">
        {t.checkout.calculating}
      </p>
    );
  }
  if (!result.ok) {
    return (
      <p className="notice" data-tone="alert" role="alert">
        {result.message}
      </p>
    );
  }

  const { quote } = result;
  const money = (amount: number) => format(amount, quote.currency);
  return (
    <dl className="grid gap-2 text-sm">
      <SummaryRow label={t.checkout.subtotal} value={money(subtotal)} />
      {quote.discountAmount > 0 ? (
        <SummaryRow label={t.checkout.discount} value={`−${money(quote.discountAmount)}`} />
      ) : null}
      <SummaryRow
        label={t.checkout.delivery}
        value={quote.shippingAmount > 0 ? money(quote.shippingAmount) : t.checkout.free}
      />
      <div className="mt-2 flex items-baseline justify-between gap-4 border-t border-line-3 pt-4">
        <dt className="text-base font-semibold">{t.checkout.total}</dt>
        <dd className="text-h4 tabular-nums">{money(quote.totalAmount)}</dd>
      </div>
      {quote.taxAmount > 0 ? (
        <SummaryRow label={t.checkout.vatPart} value={money(quote.taxAmount)} />
      ) : null}
    </dl>
  );
}

function SummaryRow({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex items-baseline justify-between gap-4">
      <dt className="text-fg-2">{label}</dt>
      <dd className="whitespace-nowrap tabular-nums">{value}</dd>
    </div>
  );
}

/** One part of the form. Its fields are locked while the order is being placed. */
function Step({ title, busy, children }: { title: string; busy: boolean; children: ReactNode }) {
  return (
    <fieldset disabled={busy} className="min-w-0">
      <legend className="mb-4 text-h4">{title}</legend>
      <div className="grid gap-x-4 gap-y-5 sm:grid-cols-2">{children}</div>
    </fieldset>
  );
}

function TextField({
  label,
  name,
  error,
  hint,
  wide = false,
  ...input
}: {
  label: string;
  name: string;
  error?: string;
  hint?: string;
  wide?: boolean;
} & InputHTMLAttributes<HTMLInputElement>) {
  const { t } = useI18n();
  const id = name.replace('.', '-');
  return (
    <div className={wide ? 'field sm:col-span-2' : 'field'}>
      <label className="field-label" htmlFor={id}>
        {label}
        {input.required ? null : <span className="font-normal text-fg-3"> ({t.checkout.optional})</span>}
      </label>
      <input
        id={id}
        name={name}
        type="text"
        aria-describedby={hint ? `${id}-hint` : undefined}
        {...errorProps(id, error)}
        {...input}
      />
      <FieldError field={id} message={error} />
      {hint && !error ? (
        <p id={`${id}-hint`} className="field-hint">
          {hint}
        </p>
      ) : null}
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
  const countryId = `${prefix}-country`;
  const countryError = errors[`${prefix}.country`];

  return (
    <>
      <TextField
        wide
        required
        label={t.checkout.recipient}
        name={`${prefix}.recipientName`}
        error={errors[`${prefix}.recipientName`]}
        autoComplete={`${prefix} name`}
      />
      <TextField
        wide
        required
        label={t.checkout.street}
        name={`${prefix}.street`}
        error={errors[`${prefix}.street`]}
        autoComplete={`${prefix} street-address`}
      />
      <TextField
        required
        label={t.checkout.city}
        name={`${prefix}.city`}
        error={errors[`${prefix}.city`]}
        autoComplete={`${prefix} address-level2`}
      />
      <TextField
        label={t.checkout.postalCode}
        name={`${prefix}.postalCode`}
        error={errors[`${prefix}.postalCode`]}
        autoComplete={`${prefix} postal-code`}
      />
      <TextField
        label={t.checkout.state}
        name={`${prefix}.state`}
        error={errors[`${prefix}.state`]}
        autoComplete={`${prefix} address-level1`}
      />
      <div className="field">
        <label className="field-label" htmlFor={countryId}>
          {t.checkout.country}
        </label>
        <select
          id={countryId}
          {...errorProps(countryId, countryError)}
          name={`${prefix}.country`}
          required
          defaultValue={
            countries.some((country) => country.code === DEFAULT_COUNTRY) ? DEFAULT_COUNTRY : countries[0]?.code
          }
          autoComplete={`${prefix} country`}
        >
          {countries.map((country) => (
            <option key={country.code} value={country.code}>
              {country.name}
            </option>
          ))}
        </select>
        <FieldError field={countryId} message={countryError} />
      </div>
      {prefix === 'shipping' ? (
        <TextField
          wide
          label={t.checkout.phone}
          name="shipping.phone"
          type="tel"
          inputMode="tel"
          placeholder="555 12 34 56"
          hint={t.checkout.phoneHint}
          error={errors['shipping.phone']}
          autoComplete="shipping tel"
        />
      ) : null}
    </>
  );
}

/** The card field is a page of Stripe, so it does not see the shop's styles or its dark theme. */
function useCardStyle() {
  const [style, setStyle] = useState({ base: { fontSize: '16px' } });
  useEffect(() => {
    const page = getComputedStyle(document.documentElement);
    const color = (name: string) => page.getPropertyValue(name).trim();
    setStyle({
      base: {
        fontSize: '16px',
        color: color('--text'),
        iconColor: color('--text-2'),
        '::placeholder': { color: color('--text-3') },
      },
      invalid: { color: color('--red'), iconColor: color('--red') },
    } as { base: { fontSize: string } });
  }, []);
  return style;
}
