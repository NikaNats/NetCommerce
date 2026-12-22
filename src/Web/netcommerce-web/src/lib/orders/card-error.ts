import type { Messages } from '@/lib/i18n';

/** The parts of a Stripe error that say what went wrong. */
interface CardFailure {
  code?: string;
  decline_code?: string;
}

const TEXT_BY_CODE: Record<string, keyof Messages['card']> = {
  incomplete_number: 'incomplete',
  incomplete_expiry: 'incomplete',
  incomplete_cvc: 'incomplete',
  invalid_number: 'number',
  incorrect_number: 'number',
  invalid_expiry_month: 'expiry',
  invalid_expiry_month_past: 'expiry',
  invalid_expiry_year: 'expiry',
  invalid_expiry_year_past: 'expiry',
  expired_card: 'expiry',
  invalid_cvc: 'cvc',
  incorrect_cvc: 'cvc',
  insufficient_funds: 'funds',
  card_declined: 'declined',
  setup_intent_authentication_failure: 'authentication',
  payment_intent_authentication_failure: 'authentication',
};

/**
 * Words a card failure in the visitor's language. Stripe's own message is not shown:
 * it has no Georgian version, and some of its errors address the developer.
 */
export function cardErrorMessage(error: CardFailure | undefined, t: Messages): string {
  const key =
    TEXT_BY_CODE[error?.decline_code ?? ''] ?? TEXT_BY_CODE[error?.code ?? ''] ?? 'other';
  return t.card[key];
}
