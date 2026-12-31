'use client';

import { X } from 'lucide-react';
import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react';

import { useI18n } from '@/lib/i18n/client';

interface Toast {
  id: number;
  message: string;
  action?: { label: string; onClick: () => void } | { label: string; href: string };
}

const SHOWN_FOR_MS = 7_000;

const ToastContext = createContext<(toast: Omit<Toast, 'id'>) => void>(() => {});

/** Shows a short message at the bottom of the screen, with an optional action such as Undo. */
export const useToast = () => useContext(ToastContext);

export function ToastProvider({ children }: { children: ReactNode }) {
  const { t } = useI18n();
  const [toast, setToast] = useState<Toast | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);

  const hide = useCallback(() => {
    clearTimeout(timer.current);
    setToast(null);
  }, []);
  const wait = useCallback(() => {
    clearTimeout(timer.current);
    timer.current = setTimeout(() => setToast(null), SHOWN_FOR_MS);
  }, []);
  const show = useCallback(
    (next: Omit<Toast, 'id'>) => {
      setToast({ ...next, id: Date.now() });
      wait();
    },
    [wait],
  );

  const action = toast?.action;
  const actionClass = 'touch shrink-0 rounded-sm px-2 py-1 font-medium underline underline-offset-4';

  return (
    <ToastContext value={show}>
      {children}
      {/* The region exists before the message does: only then is the message announced. */}
      <div
        role="status"
        aria-live="polite"
        className="pointer-events-none fixed inset-x-4 bottom-[calc(var(--bottom-nav-height)+1rem)] z-60 flex justify-center"
      >
        {toast ? (
          <div
            key={toast.id}
            // Reading or reaching for the button must not make it disappear.
            onPointerEnter={() => clearTimeout(timer.current)}
            onPointerLeave={wait}
            onFocus={() => clearTimeout(timer.current)}
            onBlur={wait}
            className="pointer-events-auto flex max-w-md animate-pop-in items-center gap-3 rounded-lg bg-primary py-2 pr-2 pl-4 text-sm text-on-primary shadow-md"
          >
            <span className="min-w-0">{toast.message}</span>
            {action && 'href' in action ? (
              <a className={actionClass} href={action.href}>
                {action.label}
              </a>
            ) : null}
            {action && 'onClick' in action ? (
              <button
                type="button"
                className={actionClass}
                onClick={() => {
                  hide();
                  action.onClick();
                }}
              >
                {action.label}
              </button>
            ) : null}
            <button type="button" className="touch rounded-sm p-1.5" aria-label={t.common.close} onClick={hide}>
              <X size={16} strokeWidth={1.75} aria-hidden="true" />
            </button>
          </div>
        ) : null}
      </div>
    </ToastContext>
  );
}
