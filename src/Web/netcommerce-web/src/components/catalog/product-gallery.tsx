'use client';

import { Expand } from 'lucide-react';
import dynamic from 'next/dynamic';
import { useRef, useState } from 'react';
import { clsx } from 'clsx';

import { ProductImage } from '@/components/catalog/product-image';
import { useI18n } from '@/lib/i18n/client';

const PhotoViewer = dynamic(() => import('@/components/catalog/photo-viewer').then((file) => file.PhotoViewer), {
  ssr: false,
});

/** Swipe through the photos, pick one below, or open one large. */
export function ProductGallery({ photos, name }: { photos: readonly string[]; name: string }) {
  const { t } = useI18n();
  const [shown, setShown] = useState(0);
  const [zoomed, setZoomed] = useState(false);
  const strip = useRef<HTMLDivElement>(null);

  const show = (at: number) => {
    setShown(at);
    strip.current?.scrollTo({ left: at * strip.current.clientWidth, behavior: 'smooth' });
  };

  if (photos.length === 0) {
    return (
      <div className="relative aspect-square overflow-hidden rounded-xl bg-muted">
        <ProductImage src={null} alt={name} sizes="1px" />
      </div>
    );
  }

  return (
    <section aria-label={t.product.photos(name)} className="min-w-0">
      <div className="relative overflow-hidden rounded-xl bg-muted">
        <div
          ref={strip}
          className="flex snap-x snap-mandatory overflow-x-auto scrollbar-none"
          onScroll={(event) =>
            setShown(Math.round(event.currentTarget.scrollLeft / event.currentTarget.clientWidth))
          }
        >
          {photos.map((src, at) => (
            <button
              key={src}
              type="button"
              // One tab stop: the others are reached with the small photos below.
              tabIndex={at === shown ? 0 : -1}
              onClick={() => setZoomed(true)}
              aria-label={`${t.product.zoom}: ${t.product.photo(at + 1, photos.length)}`}
              className="relative aspect-square w-full shrink-0 cursor-zoom-in snap-center focus-visible:-outline-offset-2"
            >
              <ProductImage src={src} alt={name} sizes="(min-width: 1024px) 58vw, 100vw" eager={at === 0} />
            </button>
          ))}
        </div>
        <span
          aria-hidden="true"
          className="pointer-events-none absolute right-3 bottom-3 flex items-center gap-2 rounded-md bg-bg px-2.5 py-1.5 text-caption tabular-nums"
        >
          {photos.length > 1 ? `${shown + 1} / ${photos.length}` : null}
          <Expand size={16} strokeWidth={1.75} />
        </span>
      </div>

      {photos.length > 1 ? (
        <ul className="mt-3 flex gap-2 overflow-x-auto p-0.5 scrollbar-none md:gap-3">
          {photos.map((src, at) => (
            <li key={src} className="shrink-0">
              <button
                type="button"
                onClick={() => show(at)}
                aria-label={t.product.photo(at + 1, photos.length)}
                aria-current={at === shown ? 'true' : undefined}
                className={clsx(
                  'relative block size-16 overflow-hidden rounded-md bg-muted outline-offset-1 md:size-20',
                  at === shown ? 'ring-2 ring-fg ring-inset' : 'opacity-75 hover:opacity-100',
                )}
              >
                <ProductImage src={src} alt="" sizes="80px" className={at === shown ? 'p-0.5 rounded-md' : undefined} />
              </button>
            </li>
          ))}
        </ul>
      ) : null}

      {zoomed ? (
        <PhotoViewer photos={photos} name={name} start={shown} onClose={() => setZoomed(false)} onShow={show} />
      ) : null}
    </section>
  );
}
