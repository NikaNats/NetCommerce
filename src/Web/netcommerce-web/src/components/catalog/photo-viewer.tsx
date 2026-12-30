'use client';

import * as Dialog from '@radix-ui/react-dialog';
import { ChevronLeft, ChevronRight, X } from 'lucide-react';
import { useState } from 'react';
import { clsx } from 'clsx';

import { ProductImage } from '@/components/catalog/product-image';
import { iconButton } from '@/components/ui/button';
import { useI18n } from '@/lib/i18n/client';

/** One photo on the whole screen. A click enlarges it at that point; the arrow keys change it. */
export function PhotoViewer({
  photos,
  name,
  start,
  onClose,
  onShow,
}: {
  photos: readonly string[];
  name: string;
  start: number;
  onClose: () => void;
  onShow: (at: number) => void;
}) {
  const { t } = useI18n();
  const [at, setAt] = useState(start);
  const [origin, setOrigin] = useState<string | null>(null);

  const go = (step: number) => {
    const next = (at + step + photos.length) % photos.length;
    setAt(next);
    setOrigin(null);
    onShow(next);
  };
  const point = (event: React.PointerEvent | React.MouseEvent) => {
    const box = event.currentTarget.getBoundingClientRect();
    const x = ((event.clientX - box.left) / box.width) * 100;
    const y = ((event.clientY - box.top) / box.height) * 100;
    return `${x}% ${y}%`;
  };

  return (
    <Dialog.Root open onOpenChange={(open) => (open ? undefined : onClose())}>
      <Dialog.Portal>
        <Dialog.Content
          aria-describedby={undefined}
          className="fixed inset-0 z-50 flex animate-fade-in flex-col bg-bg outline-none"
          onKeyDown={(event) => {
            if (event.key === 'ArrowLeft') go(-1);
            if (event.key === 'ArrowRight') go(1);
          }}
        >
          <div className="flex h-16 shrink-0 items-center justify-between gap-4 px-(--page-padding)">
            <Dialog.Title className="truncate text-sm font-medium">{name}</Dialog.Title>
            <div className="flex items-center gap-1">
              <p role="status" className="px-2 text-caption text-fg-2 tabular-nums">
                {t.product.photo(at + 1, photos.length)}
              </p>
              {photos.length > 1 ? (
                <>
                  <button type="button" className={iconButton()} aria-label={t.common.previous} onClick={() => go(-1)}>
                    <ChevronLeft size={20} strokeWidth={1.75} aria-hidden="true" />
                  </button>
                  <button type="button" className={iconButton()} aria-label={t.common.next} onClick={() => go(1)}>
                    <ChevronRight size={20} strokeWidth={1.75} aria-hidden="true" />
                  </button>
                </>
              ) : null}
              <Dialog.Close className={iconButton()} aria-label={t.common.close}>
                <X size={20} strokeWidth={1.75} aria-hidden="true" />
              </Dialog.Close>
            </div>
          </div>
          <div className="flex min-h-0 flex-1 items-center justify-center p-(--page-padding)">
            <button
              type="button"
              aria-label={t.product.zoom}
              aria-pressed={origin !== null}
              onClick={(event) => setOrigin(origin ? null : event.detail === 0 ? '50% 50%' : point(event))}
              onPointerMove={(event) => (origin && event.pointerType === 'mouse' ? setOrigin(point(event)) : undefined)}
              className={clsx(
                'relative aspect-square max-h-full w-full max-w-[min(100%,calc(100dvh-7rem))] overflow-hidden rounded-xl bg-muted',
                origin ? 'cursor-zoom-out' : 'cursor-zoom-in',
              )}
            >
              <span
                className="absolute inset-0 transition-transform duration-250"
                style={origin ? { transform: 'scale(2.2)', transformOrigin: origin } : undefined}
              >
                <ProductImage key={photos[at]} src={photos[at]!} alt={name} sizes="100vw" eager />
              </span>
            </button>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
