/**
 * @vitest-environment jsdom
 *
 * `textColourClasses` e `opacityClasses` sono il rilevatore di tre test di colore ereditato (ChatTopBar, ThreadMenu,
 * GameBand): se tornassero sempre `[]`, quei tre test resterebbero verdi per niente. Qui il rilevatore si tiene onesto,
 * una prova per direzione: vede ciò che deve vedere, e lascia passare ciò che non è un colore.
 */

import { describe, expect, it } from 'vitest';

import { opacityClasses, textColourClasses } from '../text-colour-classes';

function elementWith(className: string): Element {
  const element = document.createElement('div');
  element.className = className;
  return element;
}

describe('textColourClasses', () => {
  it('vede i colori del testo, anche con le varianti', () => {
    const element = elementWith(
      'text-white text-tint-fg lg:text-foreground dark:hover:text-[#fff] text-muted-foreground'
    );
    expect(textColourClasses(element)).toEqual([
      'text-white',
      'text-tint-fg',
      'lg:text-foreground',
      'dark:hover:text-[#fff]',
      'text-muted-foreground',
    ]);
  });

  it('lascia passare dimensioni, allineamento e a capo', () => {
    const element = elementWith(
      'text-xs text-sm text-base text-lg text-2xl text-[13px] text-left text-center text-right text-start text-end ' +
        'text-justify text-ellipsis text-clip text-wrap text-nowrap text-balance text-pretty lg:text-sm'
    );
    expect(textColourClasses(element)).toEqual([]);
  });

  it('non guarda le classi che non sono `text-*`', () => {
    expect(textColourClasses(elementWith('bg-tint font-semibold truncate opacity-60'))).toEqual([]);
  });
});

describe('opacityClasses', () => {
  it('vede l’opacità, anche con le varianti', () => {
    expect(opacityClasses(elementWith('opacity-60 hover:opacity-100 dark:opacity-[.7]'))).toEqual([
      'opacity-60',
      'hover:opacity-100',
      'dark:opacity-[.7]',
    ]);
  });

  it('non guarda ciò che non è un’opacità', () => {
    expect(
      opacityClasses(elementWith('text-tint-fg bg-tint/50 disabled:cursor-not-allowed'))
    ).toEqual([]);
  });
});
