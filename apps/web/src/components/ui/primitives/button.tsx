import * as React from 'react';

import { Slot } from '@radix-ui/react-slot';
import { cva, type VariantProps } from 'class-variance-authority';

import { cn } from '@/lib/utils';

/*
 * Colori delle varianti (#4548). Il fondo di ogni variante è una sola classe senza modificatori,
 * `bg-<token>/(--btn-fill)`, e `hover:`, `dark:` e `dark:hover:` cambiano solo la variabile; lo
 * stesso vale per il testo di `link` con `--btn-ink`. Se il consumatore passa un suo `bg-*` (o,
 * su `link`, un suo `text-*`), tailwind-merge toglie quello della variante e non resta nessuna
 * classe col modificatore a batterlo, né in tema scuro né al passaggio del mouse.
 *
 * Prima erano classi di colore (`dark:bg-primary/90`, `hover:bg-primary/90`,
 * `dark:hover:bg-primary`, `dark:bg-card`, `dark:hover:bg-muted/70`, `dark:text-primary/90`, …):
 * tailwind-merge le teneva, perché per lui un modificatore diverso è un altro gruppo, e in CSS
 * vincevano per specificità. Chi non passa un colore riceve lo stesso CSS calcolato di prima.
 */

/** 100%, 90% al passaggio del mouse, 90% in tema scuro, 100% al passaggio in tema scuro. */
const FILL_90 =
  '[--btn-fill:100%] hover:[--btn-fill:90%] dark:[--btn-fill:90%] dark:hover:[--btn-fill:100%]';

/**
 * `secondary` (#4562): in tema chiaro, al passaggio il fondo scurisce (il token col 15% di nero,
 * mescolato in oklab: 7,31:1 col bianco) invece di scendere all'85%, che dava 3,93–4,04:1. In tema
 * scuro lo hover resta quello di prima, il token pieno sotto il testo scuro (8,03:1): scurito
 * scenderebbe a 5,26:1, ancora sopra soglia, quindi il ritorno al token è una scelta, non un
 * requisito del contrasto. Dove `color-mix` manca, il CSS generato da Tailwind ripiega sul token
 * pieno: lo hover non scurisce, e il contrasto resta quello del riposo (5,18:1).
 */
const SECONDARY_FILL =
  'bg-(--btn-tone)/(--btn-fill) [--btn-tone:hsl(var(--secondary))] [--btn-fill:100%] hover:[--btn-tone:color-mix(in_oklab,hsl(var(--secondary)),black_15%)] dark:[--btn-fill:90%] dark:hover:[--btn-tone:hsl(var(--secondary))] dark:hover:[--btn-fill:100%]';

/**
 * `outline` cambia anche token: `card` al 90%, `muted` al passaggio del mouse; in tema scuro
 * `card` pieno, anche al passaggio del mouse (prima `dark:bg-card` batteva `hover:bg-muted`).
 */
const OUTLINE_FILL =
  'bg-(--btn-tone)/(--btn-fill) [--btn-tone:hsl(var(--card))] [--btn-fill:90%] hover:[--btn-tone:hsl(var(--muted))] hover:[--btn-fill:100%] dark:[--btn-fill:100%] dark:hover:[--btn-tone:hsl(var(--card))]';

/**
 * `ghost` non ha fondo a riposo (`transparent`); al passaggio `muted` pieno, al 70% in tema
 * scuro. Il tono `transparent`, e non `muted` allo 0%, tiene giusto anche il ripiego senza
 * `color-mix`, che usa il tono pieno.
 */
const GHOST_FILL =
  'bg-(--btn-tone)/(--btn-fill) [--btn-tone:transparent] [--btn-fill:100%] hover:[--btn-tone:hsl(var(--muted))] dark:hover:[--btn-fill:70%]';

/**
 * Il testo di `link`: 100%, 90% in tema scuro, 100% al passaggio in scuro. In tema chiaro resta
 * pieno anche al passaggio (#4562: all'80% dava 3,88–4,19:1); lì cambia la sottolineatura.
 */
const LINK_INK =
  'text-primary/(--btn-ink) [--btn-ink:100%] dark:[--btn-ink:90%] dark:hover:[--btn-ink:100%]';

/** #5305: premuto, il pulsante della tinta scende sulla sua ombra; niente rimbalzo né sollevamento. */
const TINT_PRESS =
  'hover:translate-y-0 motion-safe:hover:animate-none active:translate-y-[2px] active:shadow-none';

/** #5305: l'anello del focus nel colore del testo della fascia, staccato dal fondo della fascia. */
const TINT_FOCUS = 'focus-visible:ring-tint-fg focus-visible:ring-offset-tint';

const buttonVariants = cva(
  'inline-flex items-center justify-center gap-2 whitespace-nowrap rounded-lg font-semibold text-base transition-all duration-200 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 disabled:pointer-events-none disabled:opacity-50 shadow-sm hover:-translate-y-0.5 hover:shadow-md active:translate-y-0 motion-reduce:transform-none [&_svg]:pointer-events-none [&_svg]:size-4 [&_svg]:shrink-0 motion-safe:hover:animate-bounce-subtle',
  {
    variants: {
      variant: {
        default: `bg-primary/(--btn-fill) text-primary-foreground ${FILL_90}`,
        destructive: `bg-destructive/(--btn-fill) text-destructive-foreground shadow-sm ${FILL_90}`,
        outline: `border border-border ${OUTLINE_FILL} backdrop-blur-[8px] dark:backdrop-blur-none text-foreground shadow-sm`,
        secondary: `${SECONDARY_FILL} text-secondary-foreground shadow-sm`,
        ghost: `text-foreground ${GHOST_FILL}`,
        link: `${LINK_INK} underline underline-offset-4 hover:decoration-2`,
        // #5305 — i pulsanti grandi della fascia del gioco. Vanno dentro uno scope [data-tint]
        // (<GameTintScope>): colori, ombra in basso e anello del focus vengono dalla tinta.
        tint: `bg-tint-cta text-tint-cta-fg font-extrabold ${TINT_PRESS} shadow-[0_4px_0_var(--tint-cta-shadow)] hover:shadow-[0_4px_0_var(--tint-cta-shadow)] ${TINT_FOCUS}`,
        'tint-secondary': `bg-tint-alt text-tint-alt-fg border-2 border-tint-alt-border font-extrabold ${TINT_PRESS} shadow-[0_4px_0_var(--tint-alt-shadow)] hover:shadow-[0_4px_0_var(--tint-alt-shadow)] ${TINT_FOCUS}`,
      },
      size: {
        default: 'h-11 px-6',
        sm: 'h-9 rounded-md px-4 text-sm',
        lg: 'h-12 rounded-xl px-8 text-lg',
        icon: 'h-11 w-11',
        // #5305 — il pulsante grande della pagina del gioco.
        xl: 'min-h-[52px] rounded-2xl px-6 text-base',
      },
    },
    defaultVariants: {
      variant: 'default',
      size: 'default',
    },
  }
);

export interface ButtonProps
  extends React.ButtonHTMLAttributes<HTMLButtonElement>, VariantProps<typeof buttonVariants> {
  asChild?: boolean;
}

const Button = React.forwardRef<HTMLButtonElement, ButtonProps>(
  ({ className, variant, size, asChild = false, ...props }, ref) => {
    const Comp = asChild ? Slot : 'button';
    return (
      <Comp className={cn(buttonVariants({ variant, size, className }))} ref={ref} {...props} />
    );
  }
);
Button.displayName = 'Button';

export { Button, buttonVariants };
