'use client';

import { useActionState, type ReactNode } from 'react';

import { Button } from '@/components/ui/button';
import type { AdminActionState } from '@/app/admin/actions';
import { useI18n } from '@/lib/i18n/client';

/** A form around one admin action: blocks double submits and shows the outcome. */
export function ActionForm({
  action,
  submit,
  hidden = {},
  children,
}: {
  action: (state: AdminActionState, form: FormData) => Promise<AdminActionState>;
  submit: string;
  hidden?: Record<string, string>;
  children?: ReactNode;
}) {
  const { t } = useI18n();
  const [state, formAction, pending] = useActionState(action, { ok: false, message: '' });

  return (
    <form action={formAction} className="stack">
      {Object.entries(hidden).map(([name, value]) => (
        <input key={name} type="hidden" name={name} value={value} />
      ))}
      {children}
      <div>
        <Button type="submit" loading={pending}>
          {pending ? t.admin.working : submit}
        </Button>
      </div>
      <p className={state.ok ? 'text-sm text-green' : 'field-error'} role="status" aria-live="polite">
        {state.message}
      </p>
    </form>
  );
}
