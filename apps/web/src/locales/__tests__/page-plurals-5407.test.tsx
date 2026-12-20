/**
 * #5407: «1 pagine». The page counts are ICU plurals in the catalogue, read through the app's own provider.
 */
import { renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { useTranslation } from '@/hooks/useTranslation';
import { EnglishIntl, ItalianIntl } from '@/test-utils/intl-wrapper';

function italian() {
  return renderHook(() => useTranslation(), { wrapper: ItalianIntl }).result.current.t;
}
function english() {
  return renderHook(() => useTranslation(), { wrapper: EnglishIntl }).result.current.t;
}

describe('page counts are plurals (#5407)', () => {
  it.each([
    [0, '0 pagine', '0 pages'],
    [1, '1 pagina', '1 page'],
    [2, '2 pagine', '2 pages'],
    [24, '24 pagine', '24 pages'],
  ])('common.pageCount with %i', (count, it_, en) => {
    expect(italian()('common.pageCount', { count })).toBe(it_);
    expect(english()('common.pageCount', { count })).toBe(en);
  });

  it('the gamebook upload progress agrees with the total', () => {
    expect(italian()('gamebook.upload.progress', { processed: 1, total: 1 })).toBe('1 / 1 pagina');
    expect(italian()('gamebook.upload.progress', { processed: 1, total: 3 })).toBe('1 / 3 pagine');
    expect(english()('gamebook.upload.progress', { processed: 1, total: 1 })).toBe('1 / 1 page');
  });

  it('the upload page limit agrees with its maximum', () => {
    expect(italian()('upload.requirements.pages', { max: 1 })).toBe('Massimo 1 pagina');
    expect(italian()('upload.requirements.pages', { max: 500 })).toBe('Massimo 500 pagine');
    expect(english()('upload.requirements.pages', { max: 1 })).toBe('Maximum 1 page');
  });

  it('the gamebook step 3 subtitles agree with their counts', () => {
    const t = italian();
    expect(t('gamebook.upload.wizard.step3.partialSubtitle', { ok: 1, retake: 2 })).toBe(
      '1 pagina ok, 2 da riscattare per qualità migliore.'
    );
    expect(t('gamebook.upload.wizard.step3.completeSubtitle', { total: 1, high: 1 })).toBe(
      '1 pagina indicizzata, 1 ad alta confidenza.'
    );
    expect(t('gamebook.upload.wizard.step3.completeSubtitle', { total: 5, high: 4 })).toBe(
      '5 pagine indicizzate, 4 ad alta confidenza.'
    );
    const e = english();
    expect(e('gamebook.upload.wizard.step3.partialSubtitle', { ok: 1, retake: 2 })).toBe(
      '1 page ok, 2 to retake for better quality.'
    );
    expect(e('gamebook.upload.wizard.step3.completeSubtitle', { total: 1, high: 1 })).toBe(
      '1 page indexed, 1 at high confidence.'
    );
  });
});
