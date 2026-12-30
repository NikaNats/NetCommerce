import type { ReactNode } from 'react';

/** A drawing, one sentence on what is missing, and what to do about it. */
export function EmptyState({
  illustration,
  title,
  children,
  actions,
  heading: Heading = 'h2',
}: {
  illustration: ReactNode;
  title: string;
  children?: ReactNode;
  actions?: ReactNode;
  heading?: 'h1' | 'h2';
}) {
  return (
    <section className="mx-auto grid max-w-md justify-items-center gap-3 py-10 text-center md:py-16">
      <div className="mb-3 w-52 md:w-60">{illustration}</div>
      <Heading className="text-h3">{title}</Heading>
      {children ? <div className="text-fg-2">{children}</div> : null}
      {actions ? <div className="mt-4 flex flex-wrap justify-center gap-3">{actions}</div> : null}
    </section>
  );
}
