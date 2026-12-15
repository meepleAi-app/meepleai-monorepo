/**
 * Le classi di testo e di opacità rimaste su un elemento, per i test che provano un'ereditarietà di colore.
 *
 * jsdom non applica il CSS di Tailwind, quindi un test non legge il colore calcolato. Può però leggere le classi: la
 * misura AA (`game-tints-contrast.test.ts`) vale per ciò che si vede solo se il testo eredita `text-tint-fg` dalla
 * testata o dalla fascia, cioè se fra l'elemento e quell'antenato nessuno dichiara un colore proprio o un'opacità.
 * Come per `backgroundClasses` (#4539), le varianti (`lg:`, `dark:`, `hover:`…) contano: una classe col modificatore
 * batte il colore ereditato in quel tema o in quello stato.
 */

/** Le utility `text-*` che non sono un colore: dimensioni, allineamento, a capo. */
const TEXT_NOT_COLOUR =
  /^text-(?:xs|sm|base|lg|[2-9]?xl|\[\d[^\]]*\]|left|center|right|start|end|justify|ellipsis|clip|wrap|nowrap|balance|pretty)$/;

/** L'utility di una classe, senza i modificatori davanti (`dark:hover:text-white` → `text-white`). */
function utilityOf(className: string): string {
  return className.split(':').pop() ?? className;
}

/** Le classi di un elemento che danno un colore al testo, varianti comprese (`lg:text-…`, `dark:text-…`). */
export function textColourClasses(element: Element): string[] {
  return [...element.classList].filter(className => {
    const utility = utilityOf(className);
    return utility.startsWith('text-') && !TEXT_NOT_COLOUR.test(utility);
  });
}

/** Le classi di un elemento che toglierebbero opacità al testo o a ciò che contiene, varianti comprese. */
export function opacityClasses(element: Element): string[] {
  return [...element.classList].filter(className => utilityOf(className).startsWith('opacity-'));
}
