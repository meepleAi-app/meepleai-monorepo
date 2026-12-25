/**
 * #4060: il banner dei cookie sta in fondo, sopra la pagina, finché chi arriva non sceglie. Un comando sotto il banner
 * riceveva il clic del banner invece del suo: misurato con `document.elementFromPoint` sul centro di ogni comando, senza
 * scorrere la pagina, che è la condizione con cui il difetto è stato definito. Un `padding-bottom` sul documento non
 * bastava: allungava il documento e non spostava niente, quindi a scorrimento 0 il banner copriva ancora la sua fascia.
 * Al login, sul telefono, coprivano «Continua con Discord», «Continua con GitHub» e il link per registrarsi.
 *
 * Ora la pagina finisce dove il banner comincia: mentre il banner è a schermo la radice non scorre e scorre `body`, alto
 * quanto la finestra meno l'altezza misurata del banner. Il banner è uno solo: «Gestisci Cookie» nel footer apre quello
 * dell'app invece di montarne un secondo.
 *
 * Il consenso NON si semina: con il consenso dato il banner non c'è, e il difetto è invisibile. Gli spec che chiamano
 * `seedCookieConsent` misurano chi torna; questo misura chi arriva, come il telefono di un ospite alla serata.
 *
 * Su una PR verso `main-dev` Playwright non gira: lo spec si fa girare in locale
 * (`pnpm exec playwright test e2e/flows/cookie-banner-room.spec.ts --project=mobile-chrome --project=desktop-chrome`).
 */

import { expect, test, type Page } from '@playwright/test';

import { seedCookieConsent } from '../_helpers/seedCookieConsent';

test.use({ serviceWorkers: 'block' });

test.skip(
  ({ browserName }) => browserName !== 'chromium',
  'Chromium only (desktop-chrome, mobile-chrome)'
);

const banner = (page: Page) => page.getByTestId('cookie-consent-banner');

/** Una delle risoluzioni desktop più diffuse, e quella della misura della issue. Il telefono resta quello del progetto. */
async function laptopUnlessPhone(page: Page, isMobile: boolean): Promise<void> {
  if (!isMobile) await page.setViewportSize({ width: 1366, height: 768 });
}

/** Le pagine pubbliche leggono la sessione: senza sessione, il backend risponde 401. Niente API vera. */
async function signedOut(page: Page): Promise<void> {
  await page.route('**/hubs/**', route => route.abort('failed'));
  await page.route('**/api/v1/**', route => route.fulfill({ status: 401, body: '' }));
}

/**
 * I comandi a schermo il cui centro, senza scorrere, va al banner. Un comando conta solo se il suo centro è dentro la
 * finestra e dentro ogni antenato che lo ritaglia: uno tagliato dalla sua area di scorrimento è fuori vista, come uno
 * sotto la piega, non sotto il banner.
 */
async function controlsUnderTheBanner(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const cookieBanner = document.querySelector('[data-testid="cookie-consent-banner"]');
    if (!cookieBanner) return ['(nessun banner)'];
    const onScreen = (e: Element, x: number, y: number) => {
      if (x < 0 || y < 0 || x >= window.innerWidth || y >= window.innerHeight) return false;
      for (let a = e.parentElement; a && a !== document.documentElement; a = a.parentElement) {
        const cs = getComputedStyle(a);
        if (cs.overflowX === 'visible' && cs.overflowY === 'visible') continue;
        const r = a.getBoundingClientRect();
        if (x < r.left || x >= r.right || y < r.top || y >= r.bottom) return false;
      }
      return true;
    };
    return [
      ...document.querySelectorAll(
        'button, a[href], input, select, textarea, [role="button"], [role="tab"]'
      ),
    ]
      .filter(
        e =>
          ((e as HTMLElement).offsetWidth || (e as HTMLElement).offsetHeight) &&
          !cookieBanner.contains(e)
      )
      .filter(e => {
        const r = e.getBoundingClientRect();
        const x = r.x + r.width / 2;
        const y = r.y + r.height / 2;
        const at = document.elementFromPoint(x, y);
        return (
          at !== null &&
          at !== e &&
          !e.contains(at) &&
          cookieBanner.contains(at) &&
          onScreen(e, x, y)
        );
      })
      .map(
        e =>
          e.getAttribute('data-testid') ??
          e.getAttribute('aria-label') ??
          (e.textContent ?? '').trim().slice(0, 40)
      );
  });
}

test.describe('the cookie banner leaves every control free (#4060)', () => {
  test('on the login of a first visit, no control is under the banner', async ({
    page,
    isMobile,
  }) => {
    await laptopUnlessPhone(page, isMobile);
    await signedOut(page);
    await page.goto('/login');
    await expect(banner(page)).toBeVisible();
    await expect(page.getByTestId('login-register-link')).toBeVisible();

    // The banner's height is measured after it mounts, and the page settles on it: wait for the condition.
    await expect.poll(() => controlsUnderTheBanner(page)).toEqual([]);

    // And the page ends where the banner begins, at the banner's measured height.
    const { bodyBottom, bannerTop } = await page.evaluate(() => ({
      bodyBottom: document.body.getBoundingClientRect().bottom,
      bannerTop: document
        .querySelector('[data-testid="cookie-consent-banner"]')!
        .getBoundingClientRect().top,
    }));
    expect(
      Math.abs(bodyBottom - bannerTop),
      'body ends where the banner begins'
    ).toBeLessThanOrEqual(1);
  });

  test('a choice gives the page back to the window, at the same place', async ({
    page,
    isMobile,
  }) => {
    await laptopUnlessPhone(page, isMobile);
    await signedOut(page);
    await page.goto('/about');
    await expect(banner(page)).toBeVisible();
    await page.evaluate(() => {
      document.body.scrollTop = 400;
    });
    const footer = page.getByRole('contentinfo');
    const before = await footer.evaluate(el => el.getBoundingClientRect().top);

    await banner(page)
      .getByRole('button', { name: /accetta tutti/i })
      .click();
    await expect(banner(page)).toHaveCount(0);
    expect(
      await page.evaluate(() => window.scrollY),
      'the window scrolls where body was'
    ).toBeGreaterThan(0);
    const after = await footer.evaluate(el => el.getBoundingClientRect().top);
    expect(Math.abs(after - before), 'the page did not move').toBeLessThanOrEqual(2);
  });

  test('«Gestisci Cookie» opens the one banner, where the reader is', async ({
    page,
    isMobile,
  }) => {
    await laptopUnlessPhone(page, isMobile);
    await seedCookieConsent(page);
    await signedOut(page);
    await page.goto('/about');
    await expect(banner(page)).toHaveCount(0);

    // `click()` brings the button into view itself, and finds it again if the page re-renders under it.
    await page.getByRole('button', { name: 'Gestisci Cookie' }).click();

    await expect(banner(page)).toHaveCount(1);
    // Opened from the bottom of the page, the page stays at the bottom: the footer is still on screen.
    await expect(page.getByRole('contentinfo')).toBeInViewport();
    await expect.poll(() => controlsUnderTheBanner(page)).toEqual([]);

    await banner(page)
      .getByRole('button', { name: /solo essenziali/i })
      .click();
    await expect(banner(page)).toHaveCount(0);
    await expect(page.getByRole('contentinfo')).toBeInViewport();
  });

  test('on a first visit, «Gestisci Cookie» does not open a second banner', async ({
    page,
    isMobile,
  }) => {
    await laptopUnlessPhone(page, isMobile);
    await signedOut(page);
    await page.goto('/about');
    await expect(banner(page)).toHaveCount(1);

    // Before #4060 the footer mounted a banner of its own: two on screen, each blind to the other's consent.
    await page.getByRole('button', { name: 'Gestisci Cookie' }).click();
    await expect(banner(page)).toHaveCount(1);

    await banner(page)
      .getByRole('button', { name: /accetta tutti/i })
      .click();
    await expect(banner(page)).toHaveCount(0);
  });
});
