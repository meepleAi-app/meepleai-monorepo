/**
 * #4562, fetta 3: sui pulsanti `outline` e `ghost` il colore che il consumatore aggiunge si legge in AA in tutti e due
 * i temi, a riposo e al passaggio del mouse.
 *
 * Il fondo di quelle varianti cambia col tema (`card`, `muted`, o nessuno), ma il consumatore spesso aggiunge un
 * colore fisso pensato per un tema solo: un testo scuro della palette senza la sua coppia `dark:text-*`, che nello
 * scuro sta fra 1,5 e 2,9:1; un testo chiaro fisso, illeggibile nel chiaro; una tinta chiara in hover senza la coppia
 * `dark:hover:`, che nello scuro mette il testo chiaro su un fondo chiaro.
 *
 * Il test trova i `<Button>` del primitivo (`components/ui/primitives/button`) con `variant` `outline` o `ghost`, e in
 * ogni combinazione delle loro classi (vedi `class-scopes`: la variante entra nei mondi, quindi una variante e delle
 * classi che dipendono dalla stessa condizione stanno insieme solo quando succede davvero) risolve, in quattro stati,
 * il testo e il fondo che vincono, con la cascata di `class-states`:
 * - il testo è quello del consumatore, o `text-foreground` della variante; `text-current` e `text-inherit` prendono
 *   quello dell'antenato;
 * - il fondo è quello del consumatore, se ne passa uno (tailwind-merge toglie quello della variante), o quello della
 *   variante: `outline` è `card` al 90% nel chiaro, `muted` in hover, `card` pieno nello scuro anche in hover; `ghost`
 *   non ha fondo, in hover è `muted` nel chiaro e `muted` al 70% nello scuro;
 * - senza fondo, o con un fondo traslucido, conta quello che c'è sotto: il fondo del tag antenato più vicino che ne
 *   ha uno, nello stesso stato, e senza antenati colorati la pagina o una card. Fondo e testo dell'antenato vengono
 *   dalla stessa combinazione delle sue classi;
 * - un'opacità dell'elemento compone testo e fondo, insieme, su quello che c'è sotto.
 * Vale il peggiore dei casi, e il rapporto deve essere almeno 4,5:1.
 *
 * Non chiede contrasto a un pulsante inattivo (`disabled`, o stilizzato con `cursor-not-allowed`: WCAG 1.4.3), né in
 * uno stato in cui è invisibile (`opacity-0`).
 *
 * Cosa non vede:
 * - un `className` o una `variant` che arrivano da una variabile o da una mappa, e i pulsanti costruiti con
 *   `buttonVariants(…)` fuori dal componente;
 * - i modificatori che `class-states` non modella (`focus:`, `disabled:`, `aria-*:`, …);
 * - i colori che non sono né della palette né un token (le tinte di un gioco calcolate a runtime);
 * - un fondo che non sa leggere, in un antenato o nel consumatore (un gradiente, un fondo nello `style`): quello
 *   stato resta fuori dal calcolo, e `INK_4562_OUT=<file>` lo scrive in `<file>.skipped`;
 * - il pulsante a riposo sopra un antenato in hover (una riga `hover:bg-*` sotto il mouse, il pulsante no);
 * - i testi colorati fuori dai pulsanti `outline` e `ghost`: li segue #5637.
 */
import fs from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import {
  classScopes,
  sourceFiles,
  utilityOf,
  DISABLED_MARK,
  VARIANT_MARK,
  type ClassScope,
} from '@/test-utils/class-scopes';
import {
  SURFACES,
  STATES,
  fixedPaint,
  isBackground,
  isOpacity,
  isTextColour,
  over,
  tokenColour,
  tokenPaint,
  winner,
  type Paint,
  type State,
} from '@/test-utils/class-states';
import { AA_NORMAL_TEXT, contrastRatio } from '@/test-utils/wcag';

const SRC = path.resolve(__dirname, '../..');

interface InkFinding {
  readonly line: number;
  readonly variant: string;
  readonly state: string;
  readonly ink: string;
  readonly fill: string;
  readonly ratio: number;
}

const BUTTON = path.join(SRC, 'components', 'ui', 'primitives', 'button');
/** I moduli da cui si importa il `Button` del primitivo: il file, e i due barili che lo riesportano. */
const BUTTON_MODULES = new Set([
  BUTTON,
  path.join(SRC, 'components', 'ui'),
  path.join(SRC, 'components', 'ui', 'primitives'),
]);

/** Se il sorgente importa `Button` dal primitivo. */
function importsPrimitiveButton(file: string, source: string): boolean {
  return [...source.matchAll(/import\s*\{([^}]*)\}\s*from\s*'([^']+)'/g)].some(m => {
    if (!/(?:^|[\s,])Button(?:[\s,]|$)/.test(m[1]!)) return false;
    const spec = m[2]!;
    const resolved = spec.startsWith('@/')
      ? path.join(SRC, spec.slice(2))
      : spec.startsWith('.')
        ? path.resolve(path.dirname(path.resolve(SRC, file)), spec)
        : undefined;
    return resolved !== undefined && BUTTON_MODULES.has(path.normalize(resolved));
  });
}

/** Un colore, opaco o composto su ciascuno dei fondi che ha sotto. */
const onGround = (paint: Paint, ground: () => string[] | undefined): string[] | undefined => {
  if (paint.alpha >= 1) return [paint.colour];
  return ground()?.map(back => over(paint.colour, paint.alpha, back));
};

/** Il colore di un'utility di fondo, fisso o di token, o `undefined` se il modello non lo sa leggere. */
const fillPaint = (utility: string, state: State): Paint | undefined =>
  fixedPaint(utility, 'bg-') ?? tokenPaint(utility, 'bg-', state.theme);

/** Il colore del testo di un'utility, fisso o di token, o `undefined` se il modello non lo sa leggere. */
const inkPaint = (utility: string, state: State): Paint | undefined =>
  fixedPaint(utility, 'text-') ?? tokenPaint(utility, 'text-', state.theme);

/** `text-current` e `text-inherit`: il testo prende il colore dell'antenato. */
const INHERITS = new Set(['text-current', 'text-inherit']);

/** Il fondo che sta sotto un elemento e il colore del testo che l'elemento erediterebbe, presi dallo stesso mondo. */
interface Context {
  readonly ground: string;
  readonly ink: Paint;
}

/**
 * I contesti di un elemento: per ogni combinazione di classi del tag antenato più vicino, il suo fondo (composto su
 * quelli più fuori, se lascia vedere) e il suo colore del testo (o quello ereditato da più fuori). Fondo e testo
 * vengono dallo stesso mondo: una riga «attiva» bianca su rosso e una «normale» scura su bianco non danno un bianco
 * su bianco. Senza antenati, la pagina e una card col testo della pagina (`--foreground`). `undefined` se un fondo
 * o un testo il modello non lo sa leggere (un gradiente, un fondo nello `style`).
 */
function contextsOf(ancestors: readonly ClassScope[], state: State): Context[] | undefined {
  const [nearest, ...further] = ancestors;
  if (!nearest) {
    const ink = { colour: tokenColour(state.theme, 'foreground')!, alpha: 1 };
    return SURFACES[state.theme].map(ground => ({ ground, ink }));
  }
  if (nearest.styleBackground !== '') return undefined;
  let outer: Context[] | undefined | null = null;
  const fromFurther = (): Context[] | undefined =>
    outer === null ? (outer = contextsOf(further, state)) : outer;
  const out: Context[] = [];
  for (const world of nearest.worlds) {
    const inkClass = winner(world, state.mods, isTextColour);
    let ownInk: Paint | undefined;
    if (inkClass && !INHERITS.has(utilityOf(inkClass))) {
      ownInk = inkPaint(utilityOf(inkClass), state);
      if (!ownInk) return undefined;
    }
    const fillClass = winner(world, state.mods, isBackground);
    let fill: Paint | undefined;
    if (fillClass && utilityOf(fillClass) !== 'bg-transparent') {
      fill = fillPaint(utilityOf(fillClass), state);
      if (!fill) return undefined;
    }
    if (fill && fill.alpha >= 1 && ownInk) {
      out.push({ ground: fill.colour, ink: ownInk });
      continue;
    }
    const below = fromFurther();
    if (!below) return undefined;
    for (const c of below) {
      out.push({
        ground: fill ? over(fill.colour, fill.alpha, c.ground) : c.ground,
        ink: ownInk ?? c.ink,
      });
    }
  }
  return out;
}

/**
 * Un fondo dell'elemento e il fondo che ha sotto (lo stesso, se l'elemento non lascia vedere niente), con il testo
 * che l'elemento erediterebbe in quel contesto, quando il contesto serve.
 */
interface Layer {
  readonly back: string;
  readonly ground: string;
  readonly inherited?: Paint;
}

/** I fondi di un colore sui fondi che ha sotto; `undefined` se servono e il modello non li sa leggere. */
const layersOf = (
  paint: Paint,
  contexts: () => Context[] | undefined,
  needGround: boolean
): Layer[] | undefined => {
  if (paint.alpha >= 1 && !needGround) return [{ back: paint.colour, ground: paint.colour }];
  return contexts()?.map(c => ({
    back: over(paint.colour, paint.alpha, c.ground),
    ground: c.ground,
    inherited: c.ink,
  }));
};

/** Il fondo della variante, quando il consumatore non ne passa uno. */
function variantLayers(
  variant: 'outline' | 'ghost',
  state: State,
  ground: () => Context[] | undefined,
  needGround: boolean
): Layer[] | undefined {
  const hover = state.mods.has('hover');
  const card = { colour: tokenColour(state.theme, 'card')!, alpha: 1 };
  const muted = { colour: tokenColour(state.theme, 'muted')!, alpha: 1 };
  const none = { colour: '#000000', alpha: 0 };
  if (variant === 'outline') {
    if (state.theme === 'dark') return layersOf(card, ground, needGround);
    return layersOf(hover ? muted : { ...card, alpha: 0.9 }, ground, needGround);
  }
  if (!hover) return layersOf(none, ground, true);
  return layersOf(state.theme === 'dark' ? { ...muted, alpha: 0.7 } : muted, ground, needGround);
}

/** Le righe dei `<Button>` `outline` e `ghost` di un sorgente con un testo sotto 4,5:1. */
function findOneThemeInk(file: string, source: string, skipped?: string[]): InkFinding[] {
  if (!importsPrimitiveButton(file, source)) return [];
  const out: InkFinding[] = [];
  const seen = new Set<string>();
  const scopes = classScopes(file, source);
  const tags = scopes.filter(s => s.kind === 'tag');
  for (const scope of tags) {
    if (scope.tagName !== 'Button' || scope.styleBackground !== '') continue;
    // I tag che contengono il pulsante, dal più vicino.
    const ancestors = tags
      .filter(t => t !== scope && t.start < scope.start && scope.start < t.elementEnd)
      .sort((a, b) => b.start - a.start);
    for (const world of scope.worlds) {
      const variants = world.filter(c => c.startsWith(VARIANT_MARK));
      const variant = variants.length === 1 ? variants[0]!.slice(VARIANT_MARK.length) : '';
      if (variant !== 'outline' && variant !== 'ghost') continue;
      // WCAG 1.4.3: un componente inattivo non ha requisiti di contrasto.
      if (world.includes(DISABLED_MARK)) continue;
      const classes = world.filter(c => !c.startsWith(VARIANT_MARK));
      if (classes.includes('cursor-not-allowed')) continue;
      for (const state of STATES) {
        const opacityClass = winner(classes, state.mods, isOpacity);
        const opacity = opacityClass
          ? Number(utilityOf(opacityClass).slice('opacity-'.length)) / 100
          : 1;
        // Invisibile in questo stato: non c'è testo da leggere.
        if (opacity === 0) continue;
        const inkClass = winner(classes, state.mods, isTextColour);
        const inkUtility = inkClass ? utilityOf(inkClass) : 'text-foreground';
        const inherits = INHERITS.has(inkUtility);
        const ownInk = inherits ? undefined : inkPaint(inkUtility, state);
        // Il contesto serve se l'elemento lascia vedere sotto, o se il suo testo lo eredita.
        const needGround = opacity < 1 || inherits;
        const contexts = (): Context[] | undefined => contextsOf(ancestors, state);
        const fillClass = winner(classes, state.mods, isBackground);
        let layers: Layer[] | undefined;
        if (!fillClass) layers = variantLayers(variant, state, contexts, needGround);
        else if (utilityOf(fillClass) === 'bg-transparent') {
          layers = layersOf({ colour: '#000000', alpha: 0 }, contexts, true);
        } else {
          const paint = fillPaint(utilityOf(fillClass), state);
          layers = paint && layersOf(paint, contexts, needGround);
        }
        if (!layers || (!inherits && !ownInk)) {
          skipped?.push(
            `${scope.line} ${state.name}: ${!inherits && !ownInk ? inkUtility : (fillClass ?? 'antenato')}`
          );
          continue;
        }
        // L'opacità dell'elemento compone testo e fondo, insieme, su quello che c'è sotto.
        const ratio = Math.min(
          ...layers.map(({ back, ground: g, inherited }) => {
            const ink = ownInk ?? inherited!;
            return contrastRatio(
              over(over(ink.colour, ink.alpha, back), opacity, g),
              over(back, opacity, g)
            );
          })
        );
        if (ratio >= AA_NORMAL_TEXT) continue;
        const inkLabel = inkClass ?? 'text-foreground';
        const fill = [fillClass ?? `fondo di ${variant}`, opacityClass].filter(Boolean).join(' ');
        const key = `${scope.line}|${state.name}|${inkLabel}|${fill}`;
        if (seen.has(key)) continue;
        seen.add(key);
        out.push({ line: scope.line, variant, state: state.name, ink: inkLabel, fill, ratio });
      }
    }
  }
  return out;
}

describe('#4562 fetta 3 — il rilevatore dei testi di un solo tema sui pulsanti outline e ghost', () => {
  const IMPORT = `import { Button } from '@/components/ui/primitives/button';\n`;
  const found = (jsx: string, header = IMPORT): string[] =>
    findOneThemeInk('x.tsx', `${header}const x = ${jsx};`)
      .map(f => `${f.state}:${f.ink}`)
      .sort();

  it('trova il testo scuro della palette senza la coppia dark:', () => {
    expect(found(`<Button variant="outline" className="text-red-700">x</Button>`)).toContain(
      'scuro:text-red-700'
    );
  });

  it('trova il testo chiaro fisso, illeggibile nel tema chiaro', () => {
    expect(found(`<Button variant="ghost" className="text-slate-200">x</Button>`)).toContain(
      'riposo:text-slate-200'
    );
  });

  it('trova la tinta chiara in hover senza la coppia dark:hover:, col testo del consumatore e con quello ereditato', () => {
    expect(
      found(
        `<Button variant="ghost" className="text-amber-900 dark:text-amber-200 hover:bg-amber-50">x</Button>`
      )
    ).toEqual(['scuro, hover:dark:text-amber-200']);
    expect(found(`<Button variant="ghost" className="hover:bg-amber-50">x</Button>`)).toEqual([
      'scuro, hover:text-foreground',
    ]);
  });

  it('non segnala un colore con la sua coppia per lo scuro', () => {
    expect(
      found(`<Button variant="outline" className="text-red-700 dark:text-red-300">x</Button>`)
    ).toEqual([]);
    expect(
      found(
        `<Button variant="ghost" className="text-amber-900 dark:text-amber-200 hover:bg-amber-50 dark:hover:bg-amber-950">x</Button>`
      )
    ).toEqual([]);
  });

  it('a pari modificatori vince dark: su hover:, come nel foglio di Tailwind', () => {
    expect(
      found(
        `<Button variant="outline" className="text-red-800 dark:text-red-300 hover:text-red-800">x</Button>`
      )
    ).toEqual([]);
  });

  it('tiene insieme la variante e le classi che dipendono dalla stessa condizione', () => {
    expect(
      found(
        `<Button variant={on ? 'default' : 'outline'} className={on ? 'text-white' : 'text-foreground'}>x</Button>`
      )
    ).toEqual([]);
    expect(
      found(
        `<Button variant={on ? 'outline' : 'default'} className={on ? 'text-white' : 'text-foreground'}>x</Button>`
      )
    ).toContain('riposo:text-white');
  });

  it('guarda solo i pulsanti outline e ghost del primitivo', () => {
    expect(found(`<Button className="text-slate-200">x</Button>`)).toEqual([]);
    expect(found(`<button className="text-slate-200">x</button>`)).toEqual([]);
    expect(
      found(
        `<Button variant="ghost" className="text-slate-200">x</Button>`,
        `import { Button } from 'altra-libreria';\n`
      )
    ).toEqual([]);
  });

  it('senza un fondo suo, il pulsante sta sul fondo del tag antenato più vicino che ne ha uno', () => {
    expect(
      found(
        `<div className="bg-red-700 text-white"><span><Button variant="ghost" className="text-white hover:bg-red-800">x</Button></span></div>`
      )
    ).toEqual([]);
    expect(
      found(`<div><Button variant="ghost" className="text-white hover:bg-red-800">x</Button></div>`)
    ).toContain('riposo:text-white');
    // Passare sul pulsante è passare anche sul suo antenato.
    expect(
      found(
        `<div className="bg-background hover:bg-accent/50"><Button variant="ghost" className="hover:bg-destructive/10 hover:text-destructive-text">x</Button></div>`
      )
    ).toContain('hover:hover:text-destructive-text');
  });

  it("text-current e text-inherit prendono il colore del testo dell'antenato", () => {
    const row = (cls: string): string =>
      `<div className="bg-primary text-primary-foreground"><Button variant="ghost" className="${cls}">x</Button></div>`;
    expect(found(row('text-current hover:bg-primary-foreground/10'))).toEqual([]);
    expect(found(row('text-inherit hover:bg-primary-foreground/10'))).toEqual([]);
    expect(found(row('hover:bg-primary-foreground/10'))).toContain('riposo:text-foreground');
    // Il colore ereditato si misura, non si salta: qui non regge nel tema chiaro.
    expect(
      found(
        `<div className="bg-card text-amber-300"><Button variant="ghost" className="text-current">x</Button></div>`
      )
    ).toContain('riposo:text-current');
  });

  it("l'opacità dell'elemento schiarisce il testo verso il fondo che ha sotto", () => {
    expect(
      found(`<Button variant="ghost" className="opacity-50 hover:opacity-100">x</Button>`)
    ).toEqual(['riposo:text-foreground', 'scuro:text-foreground']);
  });

  it('non chiede contrasto quando il pulsante è disabled, e sì quando non lo è', () => {
    const notes = (attr: string): string =>
      `<Button variant="ghost" className={cn('px-2', !row.notes && 'opacity-40')} ${attr}>x</Button>`;
    expect(found(notes('disabled={!row.notes}'))).toEqual([]);
    expect(found(notes(''))).toContain('riposo:text-foreground');
    expect(found(`<Button variant="ghost" className="text-slate-200" disabled>x</Button>`)).toEqual(
      []
    );
    expect(
      found(`<Button variant="ghost" className="text-slate-200" disabled={busy}>x</Button>`)
    ).toContain('riposo:text-slate-200');
  });

  it("prende testo e fondo dell'antenato dallo stesso mondo, non da due diversi", () => {
    const row = (other: string): string =>
      `<div className={on ? 'bg-red-700 text-white' : '${other}'}>` +
      `<Button variant="ghost" className="text-current hover:bg-transparent">x</Button></div>`;
    expect(found(row('bg-white text-slate-900'))).toEqual([]);
    expect(found(row('bg-white text-slate-200'))).toContain('riposo:text-current');
  });

  it('eredita il testo da un antenato senza fondo, sopra il fondo di uno più fuori', () => {
    const nested = (ink: string): string =>
      `<div className="bg-red-700"><span className="${ink}">` +
      `<Button variant="ghost" className="text-current hover:bg-transparent">x</Button></span></div>`;
    expect(found(nested('text-white'))).toEqual([]);
    expect(found(nested('text-red-800'))).toContain('riposo:text-current');
  });

  it('non chiede contrasto a un pulsante inattivo o invisibile', () => {
    expect(
      found(`<Button variant="ghost" className="text-slate-200 cursor-not-allowed">x</Button>`)
    ).toEqual([]);
    expect(
      found(
        `<Button variant="ghost" className="text-slate-200 opacity-0 dark:opacity-100">x</Button>`
      )
    ).toEqual([]);
  });
});

describe('#4562 fetta 3 — i sorgenti', () => {
  it('nessun pulsante outline o ghost ha un testo sotto 4,5:1, in nessun tema e in nessuno stato', () => {
    const skipped: string[] = [];
    const offenders = sourceFiles(SRC).flatMap(file =>
      findOneThemeInk(file, fs.readFileSync(file, 'utf8'), skipped).map(
        f =>
          `${path.relative(SRC, file).replace(/\\/g, '/')}:${f.line} ${f.variant}, ${f.state}: ${f.ink} su ${f.fill} (${f.ratio.toFixed(2)})`
      )
    );
    if (process.env.INK_4562_OUT) {
      fs.writeFileSync(process.env.INK_4562_OUT, offenders.join('\n') + '\n');
      fs.writeFileSync(`${process.env.INK_4562_OUT}.skipped`, skipped.join('\n') + '\n');
    }
    expect(offenders).toEqual([]);
  }, 60_000);
});
