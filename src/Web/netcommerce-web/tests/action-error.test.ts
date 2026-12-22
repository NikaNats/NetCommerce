import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { ApiError } from '@/lib/api/client.server';
import { UserError, actionErrorMessage, adminErrorMessage } from '@/lib/api/action-error';
import { en } from '@/lib/i18n/messages/en';
import { ka } from '@/lib/i18n/messages/ka';

const failure = (status: number, body?: unknown) =>
  new ApiError(`API POST /api/v1/orders failed with ${status}`, status, 'cid-9', body);

beforeEach(() => vi.spyOn(console, 'error').mockImplementation(() => {}));
afterEach(() => vi.restoreAllMocks());

/** The shopper reads only our own texts. Technical text goes to the log. */
describe('actionErrorMessage', () => {
  it.each([
    [400, en.errors.invalid],
    [401, en.errors.signInExpired],
    [403, en.errors.notYours],
    [404, en.errors.notYours],
    [409, en.errors.conflict],
    [422, en.errors.invalid],
    [429, en.errors.tooMany],
  ])('words status %d', (status, expected) => {
    expect(actionErrorMessage(failure(status), en)).toBe(expected);
  });

  it('answers in the chosen language', () => {
    expect(actionErrorMessage(failure(409), ka)).toBe(ka.errors.conflict);
  });

  it('prefers the error code over the status and over an override', () => {
    const cause = failure(422, { code: 'Order.CouponUnknown', detail: "Coupon 'X' is not valid" });
    expect(actionErrorMessage(cause, ka, { 422: 'x' })).toBe(ka.errors.codes['Order.CouponUnknown']);
  });

  it('lets an action override one status', () => {
    expect(actionErrorMessage(failure(409), en, { 409: 'Too late.' })).toBe('Too late.');
  });

  it('never shows the server text of an unknown failure', () => {
    const cause = failure(422, { code: 'toString', detail: 'NullReferenceException at Order.cs:42' });
    expect(actionErrorMessage(cause, en)).toBe(en.errors.invalid);
  });

  it('gives a reference for support when the API fails', () => {
    expect(actionErrorMessage(failure(500), en)).toBe(en.errors.unexpected('cid-9'));
  });

  it('hides exception messages, but logs them', () => {
    const cause = new Error('connect ECONNREFUSED 10.0.0.7:8080');
    expect(actionErrorMessage(cause, ka)).toBe(ka.errors.unreachable);
    expect(console.error).toHaveBeenCalledWith(expect.any(String), cause);
  });

  it('shows an error that was written for the person', () => {
    expect(actionErrorMessage(new UserError('Choose an image first.'), en)).toBe('Choose an image first.');
  });
});

describe('adminErrorMessage', () => {
  it('shows staff the server reason, because they can act on it', () => {
    expect(adminErrorMessage(failure(409, { detail: 'SKU already exists' }), en)).toContain('SKU already exists');
    expect(adminErrorMessage(failure(422, { errors: { Name: ['Too long.'] } }), en)).toContain('Too long.');
  });

  it('does not show the reason of a server fault', () => {
    expect(adminErrorMessage(failure(500, { detail: 'SqlException' }), en)).toBe(en.errors.unexpected('cid-9'));
  });
});
