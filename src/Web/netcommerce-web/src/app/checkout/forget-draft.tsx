'use client';

import { useEffect } from 'react';

import { forgetDraft } from '@/app/checkout/checkout-draft';

/** On the page of an order: the typed address has done its job. */
export function ForgetDraft() {
  useEffect(forgetDraft, []);
  return null;
}
