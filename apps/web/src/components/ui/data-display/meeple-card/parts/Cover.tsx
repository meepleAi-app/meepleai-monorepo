'use client';

import { useState, useEffect } from 'react';

import { SafeImg } from '@/components/ui/data-display/safe-img';
import { shouldUsePlaceholder } from '@/lib/games/cover-utils';

import { entityHsl, entityIcon } from '../tokens';

import type { MeepleEntityType, MeepleCardVariant } from '../types';

interface CoverProps {
  entity: MeepleEntityType;
  variant: MeepleCardVariant;
  imageUrl?: string;
  alt?: string;
  /**
   * Stable id kept for backwards compatibility with existing consumers.
   * Post-#1856 (DEC-2) the emoji-band fallback no longer uses GameCoverPlaceholder,
   * so gameId is unused inside this component — retained to keep the consumer API
   * stable.
   */
  gameId?: string;
  /**
   * UTF-8 emoji rendered in the squat-band fallback when `imageUrl` is absent or
   * blocked. Falls back to `entityIcon[entity]`. See #1856 DEC-2/DEC-3.
   */
  coverEmoji?: string;
  /**
   * #3611 — punto focale del crop, componenti in [0,1]. Quando è assente NON viene
   * emesso alcuno stile: il rendering resta byte-identico al comportamento precedente.
   */
  coverFocal?: { x: number; y: number };
}

const aspectRatioClass: Record<MeepleCardVariant, string> = {
  grid: 'aspect-[7/10]',
  list: 'aspect-square',
  compact: 'aspect-square',
  featured: 'aspect-video',
  hero: 'aspect-video',
};

export function Cover({ entity, variant, imageUrl, alt, coverEmoji, coverFocal }: CoverProps) {
  const gradientColor = entityHsl(entity, 0.15);
  const bandGradient = `linear-gradient(135deg, ${entityHsl(entity, 0.35)} 0%, ${entityHsl(entity, 0.55)} 100%)`;

  // #1822: refuse to render BGG-hosted URLs at runtime (rate-limit + ToS).
  // `onError` flips this to true so the next render switches to emoji-band.
  const [hasImgError, setHasImgError] = useState(false);

  // Reset hasImgError when imageUrl changes (e.g., consumer updates to a new URL).
  // This ensures the component recovers from a broken URL to a valid one.
  useEffect(() => {
    setHasImgError(false);
  }, [imageUrl]);

  const usePlaceholder = hasImgError || shouldUsePlaceholder(imageUrl);

  const emoji = coverEmoji ?? entityIcon[entity];

  // #5367: `compact` is the square thumbnail of a `list` row (ListCard mounts it in 52 px with overflow hidden). The
  // grid's squat 100 px band would centre the emoji at 50 px there and show only its top half, so in the thumbnail the
  // band fills the square and the emoji is smaller.
  const isThumbnail = variant === 'compact';

  return (
    <div className={`relative overflow-hidden ${aspectRatioClass[variant]}`}>
      {usePlaceholder ? (
        <div
          data-slot="cover-emoji-band"
          className={`flex ${isThumbnail ? 'h-full' : 'h-[100px]'} w-full items-center justify-center`}
          style={{ background: bandGradient }}
          aria-hidden="true"
        >
          <span
            className={isThumbnail ? 'text-[24px]' : 'text-[38px]'}
            style={{ filter: 'drop-shadow(0 2px 6px rgba(0,0,0,.3))' }}
          >
            {emoji}
          </span>
        </div>
      ) : (
        <SafeImg
          src={imageUrl}
          alt={alt ?? ''}
          className="h-full w-full object-cover transition-transform duration-500 ease-out group-hover:scale-[1.06]"
          loading="lazy"
          onError={() => setHasImgError(true)}
          style={
            coverFocal
              ? { objectPosition: `${coverFocal.x * 100}% ${coverFocal.y * 100}%` }
              : undefined
          }
        />
      )}
      {/* Shimmer overlay */}
      <div
        className="pointer-events-none absolute inset-0 -translate-x-full transition-none group-hover:animate-[shimmer_0.8s_ease-out_forwards]"
        style={{
          background:
            'linear-gradient(105deg, transparent 40%, rgba(255,255,255,0.25) 50%, transparent 60%)',
        }}
      />
      {/* Entity gradient overlay */}
      <div
        className="pointer-events-none absolute inset-0"
        style={{
          background: `linear-gradient(to top, ${gradientColor}, transparent 60%)`,
        }}
      />
    </div>
  );
}
