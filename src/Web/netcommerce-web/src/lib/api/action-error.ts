import { ApiError } from '@/lib/api/client.server';
import type { Messages } from '@/lib/i18n';

/**
 * One user-facing language for Server Action failures.
 *
 * The person sees only texts from the message catalog, chosen by the API's error
 * `code` or by the status. Server text and exception messages are written for
 * developers, in English, so they go to the log and never to the page. The one
 * exception is adminErrorMessage, for shop staff.
 */

/** An error whose message was written for the person, in their language. */
export class UserError extends Error {}

interface ProblemDetails {
  code?: unknown;
  detail?: unknown;
  errors?: Record<string, string[]>;
}

function problemOf(cause: ApiError): ProblemDetails {
  return cause.body && typeof cause.body === 'object' ? (cause.body as ProblemDetails) : {};
}

function textForCode(cause: ApiError, t: Messages): string | undefined {
  const { code } = problemOf(cause);
  return typeof code === 'string' && Object.hasOwn(t.errors.codes, code) ? t.errors.codes[code] : undefined;
}

/**
 * `overrides` replaces the text of one status, for an action that knows more than
 * the status says (the cancel form, the checkout). A known error code always wins.
 */
export function actionErrorMessage(
  cause: unknown,
  t: Messages,
  overrides: Record<number, string> = {},
): string {
  if (cause instanceof UserError) return cause.message;

  if (!(cause instanceof ApiError)) {
    // Timeout, refused connection, or a bug: nothing in it helps the person.
    console.error('[action] failed without an API answer', cause);
    return t.errors.unreachable;
  }

  const known = textForCode(cause, t) ?? overrides[cause.status];
  if (known !== undefined) return known;

  switch (cause.status) {
    case 400:
    case 422:
      return t.errors.invalid;
    case 401:
      return t.errors.signInExpired;
    case 403:
    case 404:
      return t.errors.notYours;
    case 409:
      return t.errors.conflict;
    case 429:
      return t.errors.tooMany;
    default:
      console.error('[action] API failure', cause.correlationId, cause);
      return t.errors.unexpected(cause.correlationId);
  }
}

/**
 * For shop staff: when the message catalog has no text for the failure, show the
 * server's own reason ("SKU already exists"), because staff can act on it.
 */
export function adminErrorMessage(cause: unknown, t: Messages): string {
  if (cause instanceof ApiError && cause.status < 500 && cause.status !== 401 && !textForCode(cause, t)) {
    const { detail, errors } = problemOf(cause);
    const fieldErrors = Object.values(errors ?? {}).flat();
    if (fieldErrors.length > 0) return t.errors.server(fieldErrors.join(' '));
    if (typeof detail === 'string' && detail) return t.errors.server(detail);
  }
  return actionErrorMessage(cause, t);
}
