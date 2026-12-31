import { ArrowRight } from 'lucide-react';
import Link from 'next/link';
import type { Route } from 'next';
import type { ReactNode } from 'react';

/** A titled part of a page, with an optional link to everything behind it. */
export function Section({
  title,
  href,
  linkText,
  children,
}: {
  title: string;
  href?: string;
  linkText?: string;
  children: ReactNode;
}) {
  return (
    <section className="mt-16 md:mt-24">
      <div className="mb-6 flex items-baseline justify-between gap-x-6 md:mb-8">
        <h2 className="text-h2">{title}</h2>
        {href ? (
          <Link
            href={href as Route}
            className="touch inline-flex shrink-0 items-center gap-1.5 text-sm font-medium underline-offset-4 hover:underline"
          >
            <span className="max-sm:sr-only">{linkText}</span>
            <span className="sr-only">: {title}</span>
            <ArrowRight className="max-sm:size-5" size={16} strokeWidth={1.75} aria-hidden="true" />
          </Link>
        ) : null}
      </div>
      {children}
    </section>
  );
}
