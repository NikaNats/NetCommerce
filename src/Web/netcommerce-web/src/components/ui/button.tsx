import { cva, type VariantProps } from 'class-variance-authority';
import type { ButtonHTMLAttributes } from 'react';

/** Classes of a button. Use it on a <Link> that should look like one. */
export const button = cva(
  'inline-flex items-center justify-center gap-2 font-medium text-center rounded-md border ' +
    'transition-[color,background-color,border-color,opacity,scale] active:scale-[0.98] select-none disabled:pointer-events-none disabled:opacity-45 ' +
    'aria-disabled:pointer-events-none aria-disabled:opacity-45 [&_svg]:shrink-0',
  {
    variants: {
      variant: {
        primary: 'border-transparent bg-primary text-on-primary hover:bg-primary-hover active:bg-primary-hover',
        secondary: 'bg-bg text-fg border-line-3 hover:bg-hover active:bg-active',
        ghost: 'border-transparent text-fg hover:bg-hover active:bg-active',
        subtle: 'border-transparent bg-muted text-fg hover:bg-active',
        link: 'border-transparent px-0! text-fg underline decoration-line-3 underline-offset-4 hover:decoration-current',
        destructive: 'bg-bg text-red border-line-3 hover:bg-red-bg hover:border-red active:bg-red-bg',
      },
      size: {
        xs: 'min-h-7 px-2.5 text-xs rounded-sm touch',
        sm: 'min-h-8 px-3 text-[0.8125rem] rounded-sm touch',
        md: 'min-h-11 md:min-h-10 px-4 py-1.5 text-base md:text-sm',
        lg: 'min-h-12 px-5 py-2 text-base',
        xl: 'min-h-13 px-6 py-2 text-base',
      },
    },
    defaultVariants: { variant: 'primary', size: 'md' },
  },
);

/** A square button with only an icon. It needs an aria-label. */
export const iconButton = cva(
  'inline-flex items-center justify-center rounded-md text-fg transition-[color,background-color,scale] active:scale-[0.96] hover:bg-hover active:bg-active ' +
    'disabled:pointer-events-none disabled:opacity-45',
  {
    variants: { size: { sm: 'size-8 touch', md: 'size-11 lg:size-10' } },
    defaultVariants: { size: 'md' },
  },
);

type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> &
  VariantProps<typeof button> & { loading?: boolean };

export function Button({ variant, size, loading, className, children, disabled, type, ...rest }: ButtonProps) {
  return (
    <button
      type={type ?? 'button'}
      className={button({ variant, size, className })}
      disabled={disabled || loading}
      aria-busy={loading || undefined}
      {...rest}
    >
      {loading ? <Spinner /> : null}
      {children}
    </button>
  );
}

export function Spinner() {
  return (
    <span
      aria-hidden="true"
      className="size-4 animate-spin rounded-full border-2 border-current border-r-transparent"
    />
  );
}
