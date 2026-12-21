# SP4 — Brief Claude Design: Pricing / Plans landing page

> **Preambolo obbligatorio**: leggi `admin-mockups/briefs/_common.md` prima di iniziare.
> Tutti i token, convenzioni, DoD si applicano a questo brief.

## Contesto

La route `apps/web/src/app/(public)/pricing/page.tsx` esiste con 2 piani (Free e Premium) ma è una pagina minimale costruita inline (HeroGradient + grid di `PricingCard` primitives).

> **Allineato il 2026-12-08 alla pagina di #4387, #5232 e #5233.** I limiti dei piani non si scrivono a mano: la pagina li legge da `GET /api/v1/tiers`. La card Team non c'è più, perché il backend non ha quel piano (#5232). Il piano a pagamento non si può scegliere, perché non esiste un pagamento: la sua CTA è «Presto disponibile», un pulsante disabilitato (#5233). Le versioni precedenti di questo brief elencavano «2 giochi salvati · 10 chat al mese», una CTA verso `/register?plan=pro` e un piano Team: non riprenderle.

Manca un mockup canonico in `admin-mockups/design_files/` che la componga in un funnel d'acquisizione coerente — gap segnalato in [`docs/for-developers/audits/2026-05-12-mockup-gaps.md`](../../docs/for-developers/audits/2026-05-12-mockup-gaps.md) §5 e confermato in [`docs/for-developers/audits/2026-05-22-mockup-gaps.md`](../../docs/for-developers/audits/2026-05-22-mockup-gaps.md).

Issue tracking: **#1739** (P2 — Design v1 · B12).

Questo brief produce il mockup definitivo per `/pricing`, allineando l'attuale page.tsx al pattern delle public landing già consegnate (`public.html` con HeroGradient + value-prop block + sezioni in cards).

## Fonti di riferimento

- `_common.md` — entity palette + typography + responsive contract + light/dark obbligo
- `tokens.css` — **source of truth tokens** (HSL CSS vars); la pagina di oggi usa `--c-game` (entity orange) per la card evidenziata e per le CTA (`PricingCard`, `entity="game"`)
- **Mockup esistenti come pattern**:
  - `admin-mockups/design_files/public.html` + `public.jsx` (root, sezione PricingPage) — current scope minimale di partenza
  - `admin-mockups/design_files/sp3-*.html` — pattern public-secondary v2 (footer/header)
  - `admin-mockups/design_files/02-desktop-patterns.html` — pattern hero gradient + grid
  - `admin-mockups/design_files/05-dark-mode.html` — light/dark verification surface
- **Codebase**:
  - `apps/web/src/app/(public)/pricing/page.tsx` (guscio server) e `page-client.tsx` (corpo) — current implementation (2 piani, vedi tabella sotto)
  - `apps/web/src/components/ui/pricing-card/pricing-card.tsx` — primitive `PricingCard` esistente con prop `highlighted` per il piano raccomandato e `cta.disabled` per una CTA non cliccabile
  - `apps/web/src/components/ui/hero-gradient.tsx` — primitive Hero

## Audience

- **Visitatori non-loggati** (primary): landing pubblica linkata da homepage / footer / nav
- **Free user in upgrade-intent** (secondary): user loggati che cliccano upsell banner / quota-exceeded modal

Mobile-first obbligatorio: la pagina deve essere completa in 375px (single column) e responsive da 768px in su (2 col, le due card lato a lato).

## Piani (aggiornato 2026-12-08)

I piani sono quelli del backend (`TierDefinition`). **NON inventare piani, prezzi o limiti** senza esplicita richiesta utente.

| Piano | Prezzo | Highlight | CTA | Audience |
|---|---|---|---|---|
| Free | €0 | no | «Inizia gratis» → `/register` | Esploratori, casual gamer |
| Premium (nome dal `DisplayName` del piano) | €9/mese | **sì** (`highlighted: true`) | «Presto disponibile», pulsante disabilitato: nessuno può pagare (#5233) | Boardgamer serio, gioca spesso |

**Cosa mostra ogni card** (la lista canonica è `PLANS` in `apps/web/src/app/(public)/pricing/page-client.tsx`):

- **Limiti, letti da `GET /api/v1/tiers`:** domande al giorno, giochi in libreria, giochi privati. Un limite `null` si scrive «… senza limite». Nel mockup usa dei segnaposto (`N domande al giorno`), non numeri: i numeri li decide l'admin da `/admin/config/tiers`.
- **Nessuna voce qualitativa nelle card (#5268).** «Multi-agent completo», «Priority support» e «Support community» non esistevano; «RAG hybrid search» e «Game nights & diary» valgono per tutti i piani; «Session mode base» non diceva quale limite. Ciò che vale in tutti i piani lo dice una riga sotto le card. Non rimettere voci per piano che il codice non applica.

## Schermate da produrre (4 totali)

### S1. Desktop landing — light mode (1280px+)

**File**: `admin-mockups/design_files/sp4-pricing.html` + `sp4-pricing.jsx`

**Pattern**: HeroGradient full-width + 2-col pricing grid + feature comparison + FAQ + footer CTA.

**Sezioni** (in ordine verticale):

1. **HeroGradient**:
   - Title: `Semplice, trasparente, [board-game friendly]` — l'ultimo span con `color: hsl(var(--c-game))` (entity orange) come in current page.tsx
   - Subtitle: `Nessun contratto. Durante l'alpha MeepleAI è gratuito.` («Cancella quando vuoi» è stato tolto: nessun meccanismo lo applica, #5233; «gratuito per sempre» è stato tolto in #5268)
   - No CTA inline (la grid sotto serve quel ruolo)

2. **Pricing cards grid** (2 col on desktop, grid-cols-2 gap-6):
   - 2 `PricingCard`, Free e Premium
   - Premium highlighted: border `--c-game` 2px + badge «Consigliato» sopra il nome, come fa oggi `PricingCard`
   - Each card: nome del piano (h3, font weight 600) + prezzo (display large, h1 size) + descrizione 1-line + checklist (le tre righe dei limiti, nient'altro) + CTA button full-width
   - La CTA di Premium è disabilitata («Presto disponibile»): disegna lo stato disabilitato, leggibile

3. **Feature comparison matrix** (nuova sezione, opzionale ma richiesta in #1739):
   - Table responsive 3-col (Feature label · Free · Premium) con check/cross icons coerenti
   - Coperture: solo ciò che i piani applicano davvero, cioè i limiti letti dalla rotta. Sotto le card, una riga: «In tutti i piani: le risposte sui regolamenti dei tuoi giochi, il catalogo della community, le serate di gioco e il diario.» (#5268)
   - Visivo: header sticky, rows alternate background `--bg-card-subtle`, cell `--c-success` green check / `--c-muted` cross
   - Mobile: collapse a horizontal scroll OR accordion per-tier (designer choice — documenta nel mockup)

4. **FAQ commerciale** (3 domande chiave):
   - Pattern accordion (FAQ already in design system via `Accordion` primitive — check `admin-mockups/design_files/01-screens.html`)
   - Domande candidate (Q proposte; designer può ricambiare il wording). Solo domande con una risposta vera oggi: nessun pagamento, rimborso, disdetta o cambio di piano esiste ancora (#5233), quindi non vanno chieste.
     - "MeepleAI è gratuito?" (la stessa risposta della FAQ `q13`: gratuito durante l'alpha; piani e limiti su `/pricing`, #5249)
     - "Cosa succede quando finisco le domande di oggi?" (il conteggio riparte a mezzanotte UTC)
     - "Quando si potrà scegliere Premium?" (la risposta onesta oggi è «non ha ancora una data»)

5. **Footer CTA block**:
   - Banner full-width con `--bg-gradient-game-soft` o coerente con hero
   - Title: "Pronto a portare le tue serate di gioco al livello successivo?"
   - Dual CTA: primary "Inizia gratis" (`/register`) + secondary outline "Confronta tutti i piani" (anchor a #pricing-grid)

### S2. Desktop landing — dark mode (1280px+)

Stesso layout di S1 con `data-theme="dark"` applicato. Verifica:
- HeroGradient: gradient deve mantenere leggibilità (no contrast loss sull'header text)
- Card Premium highlighted: il border `--c-game` resta visibile; la CTA disabilitata resta leggibile
- Tabella comparativa: alternate row background non rompe contrast WCAG AA
- FAQ accordion: hover/expand state coerenti

### S3. Mobile landing — light mode (375px)

**Pattern**: single column. HeroGradient con title size scalato (h2 invece di h1), 2 card una sopra l'altra, feature matrix collapsed (vedi nota S1 §3 — accordion-per-tier consigliato), FAQ stesso accordion ridotto a single column.

Stati specifici:
- Pricing card highlighted: stesso border, con il badge «Consigliato»
- CTA button: full-width 100% in ogni card
- Footer CTA: stack verticale (primary sopra, secondary sotto)

### S4. Mobile landing — dark mode (375px)

Come S3 con `data-theme="dark"`. Verifica WCAG AA contrast su tutti gli elementi interattivi.

## Stati / edge cases

- **Empty state**: un piano assente dalla risposta non ha una card (niente nome né numeri inventati)
- **Loading state**: due skeleton al posto delle card, con un testo per i lettori di schermo («Carico i piani Free e a pagamento…»). Il server di norma manda già le card nell'HTML (ISR, 60 s): il caricamento si vede solo se la lettura sul server non è riuscita
- **Error state**: un avviso («Non riesco a leggere i limiti dei piani…») al posto delle card, senza numeri
- **Mobile menu integration**: la nav pubblica esistente (`public.html` header pattern) deve avere link "Pricing" attivo quando in questa pagina

## Componenti v2 da designare

Riusa al massimo le primitive esistenti — non inventare:
- `HeroGradient` (esistente in `apps/web/src/components/ui/hero-gradient.tsx`) — riusa as-is
- `PricingCard` (esistente in `apps/web/src/components/ui/pricing-card/pricing-card.tsx`) — riusa as-is con prop `highlighted` per Premium e `cta.disabled` per la sua CTA
- `Accordion` (verificare path esatto) — per FAQ
- `Button` (esistente, variant `primary` + `outline`) — per CTA

Nuove primitive da introdurre (se servono):
- `FeatureComparisonTable` — pattern table con check/cross icons + sticky header + mobile-collapse strategy (accordion-per-tier o horizontal scroll, designer decide e documenta)
- `FAQItem` — eventuale wrapper se l'`Accordion` esistente non copre il pattern Q/A pubblicato

## Acceptance criteria (DoD)

- [ ] 4 file consegnati: `sp4-pricing.html` + `sp4-pricing.jsx` (per S1+S2 desktop) + frames mobile inline tramite media query
- [ ] Naming canonico: `sp4-pricing.html` + `sp4-pricing.jsx` sotto `admin-mockups/design_files/`
- [ ] `.fidelity.json` companion con `design_intent: "current"` + `viewports: ["mobile", "desktop"]` + `tokens_used: "canonical_only"` (come da pattern DS-17 Phase 2.5)
- [ ] Light + dark mode entrambe coperte (4 viewport totali: 375 light, 375 dark, 1280 light, 1280 dark)
- [ ] WCAG AA contrast verificato su tutti gli elementi interattivi
- [ ] Riuso primitive esistenti (no nuovi token/color invented)
- [ ] Update `admin-mockups/MOCKUPS_INDEX.md` con riga `/pricing` → `sp4-pricing.html`
- [ ] Update `docs/for-developers/frontend/v2-migration-matrix.md` se applicabile (verificare riga `/pricing`)
- [ ] Update `docs/for-developers/audits/2026-05-12-mockup-gaps.md` chiudendo gap #5 → CLOSED

## Out of scope

- Implementazione FE (segue mockup tramite stub extraction, tracciato in separata PR)
- Integrazione Stripe / backend billing
- A/B test variants (singolo set canonico)
- Tier policy decision (sono decise nelle issue: #4387 per i limiti, #5232 per Team, #5233 per la CTA — vedi tabella sopra)
- Annual-vs-monthly toggle (deferred a futura iterazione se richiesto)
- Testimonial / social-proof block (deferred — non scope MVP)

## Decisioni richieste (block handoff fino a risposta)

**DEC-1 — Mobile feature comparison strategy**: nel mockup mobile (375px), la feature matrix 3-col va presentata come:
- **A**: Horizontal scroll della table (pattern dataset-heavy, mantiene comparativa side-by-side)
- **B**: Accordion-per-tier (Free expandable → Premium expandable), feature lista per ciascuno
- **C**: Sticky tier-tab header + content swap (2 buttons "Free | Premium" → renderizza features del piano selezionato)

**Recommended**: **B** (accordion-per-tier) — più tap-friendly, sicuro su small screens, no horizontal scroll che è anti-pattern mobile per content commerciale.

**DEC-2 — FAQ count + ordinamento**: quante domande?

**Recommended**: **3**, quelle sopra. Cambio piano, rimborso, account aggiuntivi e metodi di pagamento non hanno oggi una risposta vera (#5232, #5233): tornano quando ci sarà un pagamento.

**DEC-3 — Tier badge wording**: "Più scelto" / "Raccomandato" / "Best value"?

**Oggi**: la pagina usa **«Consigliato»** (`pricing-card.tsx`). Cambiarlo è una scelta di design, da fare nel mockup e poi nel componente. Coerente con il tone of voice italiano del titolo («board-game friendly», `apps/web/src/app/(public)/pricing/page-client.tsx`): evita anglicismi salvo necessario.

---

**Effort estimate**: 1.5-2 giorni mockup + 0.5 giorni di consolidation (fidelity.json + index updates).

**Sequenza consegna**: S1 → S3 → S2 → S4 (light desktop → light mobile → dark desktop → dark mobile, riusa la prima coppia per validare i token poi propaga al dark).
