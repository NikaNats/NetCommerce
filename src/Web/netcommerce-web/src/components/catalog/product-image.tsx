'use client';

import { ImageOff } from 'lucide-react';
import Image from 'next/image';
import { useState } from 'react';
import { clsx } from 'clsx';

const optimizable = (src: string) => {
  const origin = process.env.OPTIMIZED_IMAGE_ORIGIN;
  return Boolean(origin) && src.startsWith(`${origin}/`);
};

/**
 * A square product photo on the shop's photo background. If the optimizer cannot deliver it,
 * the original is shown; without any photo there is a quiet placeholder.
 */
export function ProductImage({
  src,
  alt,
  sizes,
  eager = false,
  className,
}: {
  src: string | null;
  /** Empty when the name of the product stands next to the photo. */
  alt: string;
  sizes: string;
  /** For the photo that is visible first. */
  eager?: boolean;
  className?: string;
}) {
  const [attempt, setAttempt] = useState<'optimized' | 'original' | 'none'>('optimized');

  if (!src || attempt === 'none') {
    return (
      <span className="absolute inset-0 flex items-center justify-center text-fg-3">
        <ImageOff size={24} strokeWidth={1.5} aria-hidden="true" />
        {alt ? <span className="sr-only">{alt}</span> : null}
      </span>
    );
  }

  const direct = attempt === 'original' || !optimizable(src);
  return (
    <Image
      src={src}
      alt={alt}
      fill
      sizes={sizes}
      unoptimized={direct}
      loading={eager ? 'eager' : 'lazy'}
      fetchPriority={eager ? 'high' : undefined}
      onError={() => setAttempt(direct ? 'none' : 'original')}
      // The line keeps the edge of a light photo visible on a light page.
      className={clsx('rounded-[inherit] object-cover outline-1 -outline-offset-1 outline-(--photo-edge)', className)}
    />
  );
}
