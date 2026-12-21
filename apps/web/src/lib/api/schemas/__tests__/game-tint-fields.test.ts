/**
 * #5305: la tinta del gioco nei DTO. Il client riceve solo il nome; una risposta senza tinta (cache
 * precedente) o con un nome che il client non conosce ricade sulla tinta della casa, invece di far
 * fallire tutta la lettura del gioco.
 */
import { describe, expect, it } from 'vitest';

import { PrivateGameDtoSchema } from '../private-games.schemas';
import { SharedGameDetailSchema } from '../shared-games.schemas';

describe('tint nei DTO dei giochi (#5305)', () => {
  it('il dettaglio del catalogo porta tint e tintIsOverridden', () => {
    const shape = SharedGameDetailSchema.shape;
    expect(shape.tint.parse('Bosco')).toBe('Bosco');
    expect(shape.tintIsOverridden.parse(true)).toBe(true);
  });

  it('senza tinta, o con un nome sconosciuto, è Terracotta', () => {
    const shape = SharedGameDetailSchema.shape;
    expect(shape.tint.parse(undefined)).toBe('Terracotta');
    expect(shape.tint.parse('Arcobaleno')).toBe('Terracotta');
    expect(shape.tintIsOverridden.parse(undefined)).toBe(false);
  });

  it('il gioco privato porta la tinta, Terracotta se manca', () => {
    const shape = PrivateGameDtoSchema.shape;
    expect(shape.tint.parse('Terracotta')).toBe('Terracotta');
    expect(shape.tint.parse(undefined)).toBe('Terracotta');
  });
});
