import fs from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

/**
 * #4060: the cookie banner is `position: fixed` at the bottom, over the page. While it is on screen
 * it sets `data-cookie-banner` on the document root (CookieConsentBanner), and the page has to make
 * room for it: a control under the banner gets the banner's click instead of its own.
 *
 * A `padding-bottom` on `body` is not room. It lengthens the document and moves nothing, so at
 * scroll 0 the banner still covers what sits in its band, and that, without scrolling, is how the
 * defect was measured. The room is a scroll area that ends where the banner begins: the root stops
 * scrolling and `body` scrolls, as tall as the window minus the banner's measured height.
 */
const css = fs.readFileSync(path.join(__dirname, '../globals.css'), 'utf8');

/** The declarations of the rule whose selector is exactly `selector`. */
function declarationsOf(selector: string): string {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const match = css.match(new RegExp(`(?:^|[}\\s])${escaped}\\s*\\{([^}]*)\\}`));
  if (!match) throw new Error(`globals.css has no rule for ${selector}`);
  return match[1].replace(/\/\*[\s\S]*?\*\//g, '');
}

describe('globals.css: the page makes room for the cookie banner (#4060)', () => {
  it('stops the root from scrolling while the banner is on screen', () => {
    expect(declarationsOf('html[data-cookie-banner]')).toMatch(/(?:^|;|\s)overflow:\s*hidden\s*;/);
  });

  it('makes body the scroll area, as tall as the window minus the banner', () => {
    const body = declarationsOf('html[data-cookie-banner] body');
    expect(body).toMatch(
      /(?:^|;|\s)height:\s*calc\(\s*100dvh\s*-\s*var\(--cookie-banner-height\b[^;]*\)\s*;/
    );
    expect(body).toMatch(/(?:^|;|\s)overflow-y:\s*auto\s*;/);
  });

  it('no longer pads body by the banner height, which would leave a dead strip under the scroll area', () => {
    expect(css).not.toMatch(/padding-bottom:\s*var\(--cookie-banner-height/);
  });
});
