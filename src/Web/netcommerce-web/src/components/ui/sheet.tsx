'use client';

import * as Dialog from '@radix-ui/react-dialog';
import { X } from 'lucide-react';
import { clsx } from 'clsx';
import type { ReactNode } from 'react';

import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

const SIDES = {
  right:
    'inset-y-0 right-0 w-full max-w-[27.5rem] data-[state=open]:animate-from-right data-[state=closed]:animate-to-right',
  left: 'inset-y-0 left-0 w-[min(22rem,88vw)] data-[state=open]:animate-from-left data-[state=closed]:animate-to-left',
  bottom:
    'inset-x-0 bottom-0 max-h-[88dvh] rounded-t-2xl data-[state=open]:animate-from-bottom data-[state=closed]:animate-to-bottom',
};

/** A panel that slides in from an edge. Radix keeps the focus inside and closes it on Escape. */
export function Sheet({
  open,
  onOpenChange,
  side,
  title,
  footer,
  children,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  side: keyof typeof SIDES;
  title: ReactNode;
  footer?: ReactNode;
  children: ReactNode;
}) {
  const { t } = useI18n();
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Overlay />
        <Dialog.Content
          aria-describedby={undefined}
          className={clsx('fixed z-50 flex flex-col bg-raised shadow-md outline-none', SIDES[side])}
        >
          <div className="flex h-16 shrink-0 items-center justify-between gap-4 border-b border-line-2 pr-3 pl-5">
            <Dialog.Title className="text-h4">{title}</Dialog.Title>
            <Dialog.Close className={iconButton()} aria-label={t.common.close}>
              <X size={20} strokeWidth={1.75} aria-hidden="true" />
            </Dialog.Close>
          </div>
          <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain px-5 py-5">{children}</div>
          {footer ? (
            <div className="shrink-0 border-t border-line-2 px-5 pt-4 pb-[max(1rem,env(safe-area-inset-bottom))]">
              {footer}
            </div>
          ) : null}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

export function Overlay() {
  return (
    <Dialog.Overlay className="fixed inset-0 z-50 bg-overlay data-[state=open]:animate-fade-in data-[state=closed]:animate-fade-out" />
  );
}
