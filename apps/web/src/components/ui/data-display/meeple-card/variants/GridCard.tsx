'use client';

import type { ReactElement } from 'react';

import Link from 'next/link';

import { useConnectionSource } from '../hooks/useConnectionSource';
import { AccentBorder } from '../parts/AccentBorder';
import { CardFooter } from '../parts/CardFooter';
import { ConnectionChipStrip } from '../parts/ConnectionChipStrip';
import { Cover } from '../parts/Cover';
import { CoverAttributionChip } from '../parts/CoverAttributionChip';
import { EntityBadge } from '../parts/EntityBadge';
import { ManaPips } from '../parts/ManaPips';
import { MenuPlaceholder } from '../parts/MenuPlaceholder';
import { MetaChips } from '../parts/MetaChips';
import { QuickActions } from '../parts/QuickActions';
import { Rating } from '../parts/Rating';
import { TagStrip } from '../parts/TagStrip';
import { entityHsl } from '../tokens';

import type { MeepleCardProps } from '../types';

export function GridCard(props: MeepleCardProps) {
  const {
    entity,
    title,
    id,
    subtitle,
    imageUrl,
    coverEmoji,
    headingLevel,
    rating,
    ratingMax,
    metadata = [],
    tags = [],
    status,
    badge,
    actions = [],
    manaPips,
    showQuickActions,
    onClick,
    href,
    className = '',
    attribution,
    coverEditSlot,
    actionsSlot,
    coverFocal,
  } = props;
  const testId = props['data-testid'];

  const { source, items: csItems, variant: csVariant } = useConnectionSource(props);

  const glowColor = entityHsl(entity, 0.4);

  // With a coverEditSlot the hover-lift moves to the wrapper (see withSlot below) so the
  // card and its sibling affordance lift together; stripping it here avoids a double lift.
  // #5081: the actions slot sits in the same wrapper, so the same rule applies to it.
  const hasSlot = Boolean(coverEditSlot || actionsSlot);
  const liftClass = hasSlot ? '' : 'hover:-translate-y-1.5';
  const rootClassName = `group relative flex cursor-pointer flex-col overflow-hidden rounded-2xl border border-[var(--mc-border)] bg-[var(--mc-bg-card)] shadow-[var(--mc-shadow-sm)] outline-2 outline-offset-2 outline-transparent backdrop-blur-[12px] backdrop-saturate-[180%] transition-all duration-[350ms] [transition-timing-function:cubic-bezier(0.4,0,0.2,1)] ${liftClass} hover:shadow-[var(--mc-shadow-xl)] hover:outline-[var(--mc-glow)] ${className}`;
  const rootStyle = { '--mc-glow': glowColor } as React.CSSProperties;

  const content = (
    <>
      <AccentBorder entity={entity} />
      <div className="relative">
        {/* #5415, as #5410 in ListCard: the title is in the heading of this card, next to the cover and inside the same
            link or button. An alt text would repeat it in the accessible name («Catan Catan …»): the cover is decorative. */}
        <Cover
          entity={entity}
          variant="grid"
          imageUrl={imageUrl}
          alt=""
          gameId={id}
          coverEmoji={coverEmoji}
          coverFocal={coverFocal}
        />
        {/* Top-left badge stack: EntityBadge only (StatusBadge moved to footer per #1856 DEC-5). */}
        <div
          className="absolute left-2.5 top-2 z-10 flex flex-col items-start gap-1"
          data-slot="badge-stack"
        >
          <EntityBadge entity={entity} stacked />
        </div>
        {/* Top-right hover-visible 3-dot menu placeholder (#1856 DEC-4). */}
        {!href && !actionsSlot && (!showQuickActions || actions.length === 0) && (
          <MenuPlaceholder />
        )}
        {tags.length > 0 && <TagStrip tags={tags} entity={entity} topClass="top-9" />}
        {showQuickActions && actions.length > 0 && <QuickActions actions={actions} />}
      </div>
      <div className="flex flex-1 flex-col gap-[3px] px-3.5 py-2.5 pb-2">
        {(() => {
          const HeadingTag = `h${headingLevel ?? 3}` as 'h2' | 'h3' | 'h4';
          return (
            <HeadingTag className="text-[0.95rem] font-bold leading-tight text-[var(--mc-text-primary)]">
              {title}
            </HeadingTag>
          );
        })()}
        {subtitle && (
          <p className="text-[0.78rem] leading-tight text-[var(--mc-text-secondary)]">{subtitle}</p>
        )}
        {rating !== undefined && <Rating value={rating} max={ratingMax} />}
        {metadata.length > 0 && <MetaChips metadata={metadata} />}
        <CoverAttributionChip attribution={attribution} />
      </div>
      {manaPips && manaPips.length > 0 && <ManaPips pips={manaPips} size="md" />}
      {source === 'connections' && csItems.length > 0 && (
        <ConnectionChipStrip connections={csItems} variant={csVariant} />
      )}
      {/* Footer: StatusDot + uppercase mono badge (#1856 DEC-5). */}
      <CardFooter status={status} badge={badge} />
    </>
  );

  // #3470 Slice 1d-c — an optional cover-edit affordance renders OUTSIDE the anchor/button
  // root (avoids axe nested-interactive) inside a `group relative` wrapper that supplies the
  // hover + positioning context for a hover-revealed absolute affordance. When the slot is
  // absent the card root is returned unchanged, so every existing consumer is byte-identical.
  const withSlot = (card: ReactElement): ReactElement =>
    hasSlot ? (
      // `grid` makes the single in-flow child (the card) stretch to the row height like the
      // card did before (CSS Grid `align-items: stretch`), preserving equal-height rows.
      // The hover-lift lives here (not on the card) so the card + its absolutely-positioned
      // sibling affordance lift together — no detachment on hover.
      <div className="group relative grid transition-transform duration-[350ms] [transition-timing-function:cubic-bezier(0.4,0,0.2,1)] hover:-translate-y-1.5">
        {card}
        {coverEditSlot}
        {actionsSlot}
      </div>
    ) : (
      card
    );

  if (href) {
    return withSlot(
      <Link
        href={href}
        prefetch
        className={`${rootClassName} no-underline`}
        style={rootStyle}
        data-entity={entity}
        data-testid={testId}
      >
        {content}
      </Link>
    );
  }

  return withSlot(
    <div
      className={rootClassName}
      style={rootStyle}
      onClick={onClick}
      role={onClick ? 'button' : undefined}
      tabIndex={onClick ? 0 : undefined}
      data-entity={entity}
      data-testid={testId}
    >
      {content}
    </div>
  );
}
