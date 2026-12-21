/**
 * NotificationItem Component (Issue #2053)
 *
 * Individual notification card in the panel.
 * Displays notification with icon, title, message, timestamp.
 *
 * Features:
 * - Click to mark as read and navigate to link
 * - Visual distinction for unread (bold, background)
 * - Severity-based icon and color
 * - Relative timestamp (e.g., "2 hours ago")
 * - Truncated message with hover tooltip
 */

'use client';

import {
  Bot,
  Calendar,
  CheckCircle2,
  Info,
  AlertTriangle,
  XCircle,
  FileCheck,
  Link as LinkIcon,
  UserPlus,
} from 'lucide-react';
import { useRouter } from 'next/navigation';

import { PdfStatusBadge } from '@/components/pdf';
import type { NotificationDto } from '@/lib/api';
import { logger } from '@/lib/logger';
import { isSafeRelativeLink } from '@/lib/url-safety';
import { cn } from '@/lib/utils';
import { useNotificationStore } from '@/stores/notification/store';

import { SeatProposalActions, seatProposalSessionId } from './SeatProposalActions';

export interface NotificationItemProps {
  notification: NotificationDto;
}

export function NotificationItem({ notification }: NotificationItemProps) {
  const router = useRouter();
  const markAsRead = useNotificationStore(state => state.markAsRead);

  const handleClick = () => {
    // Mark as read
    if (!notification.isRead) {
      void markAsRead(notification.id);
    }

    // Navigate to link if exists, otherwise resolve deep link from metadata.
    // Issue #2182: guard against open-redirect via untrusted notification.link.
    // getNotificationDeepLink() always returns relative paths (safe); only
    // notification.link is the untrusted surface.
    const target = notification.link ?? getNotificationDeepLink(notification);
    if (isSafeRelativeLink(target)) {
      router.push(target!);
    } else if (target) {
      logger.warn('Rejected unsafe target in NotificationItem', {
        metadata: {
          linkMasked: target?.slice(0, 32),
          notificationId: notification.id,
        },
      });
    }
  };

  const { icon: Icon, color } = getSeverityConfig(notification.severity);
  const TypeIcon = getTypeIcon(notification.type);

  // Format relative timestamp
  const timeAgo = getRelativeTime(new Date(notification.createdAt));

  // Check if PDF-related notification (Issue #4217)
  const isPdfNotification =
    notification.type === 'document_ready' || notification.type === 'document_processing_failed';

  // Check if KB indexing complete notification (Issue #4947)
  const isKbReady = notification.type === 'document_ready';

  // #5368: a seat proposed at a live game is answered from here. The answer buttons sit outside the card's button,
  // since a button cannot hold another.
  const seatProposal = seatProposalSessionId(notification) != null;

  const card = (
    <button
      onClick={handleClick}
      className={cn(
        'w-full text-left p-3 hover:bg-muted/50 transition-colors cursor-pointer',
        !notification.isRead && 'bg-muted/30 font-medium'
      )}
      aria-label={`Notification: ${notification.title}`}
      aria-pressed={!notification.isRead}
    >
      <div className="flex gap-3">
        {/* Icon */}
        <div className={cn('flex-shrink-0 mt-0.5', color)}>
          {Icon && <Icon className="h-5 w-5" />}
        </div>

        {/* Content */}
        <div className="flex-1 min-w-0">
          {/* Title with type icon and PDF status badge */}
          <div className="flex items-center gap-2 mb-1 flex-wrap">
            <TypeIcon className="h-4 w-4 text-muted-foreground flex-shrink-0" />
            <span className="text-sm truncate">{notification.title}</span>
            {/* New: PdfStatusBadge for PDF notifications (Issue #4217) */}
            {isPdfNotification && (
              <PdfStatusBadge
                state={notification.type === 'document_ready' ? 'ready' : 'failed'}
                variant="compact"
                showIcon={false}
              />
            )}
          </div>

          {/* Message (truncated to 50 chars for dropdown preview) */}
          <p
            className="text-xs text-muted-foreground line-clamp-2"
            title={notification.message.length > 50 ? notification.message : undefined}
          >
            {notification.message.length > 50
              ? `${notification.message.slice(0, 50)}...`
              : notification.message}
          </p>

          {/* Timestamp */}
          <p className="text-xs text-muted-foreground/70 mt-1">{timeAgo}</p>

          {/* KB-ready CTA (Issue #4947) */}
          {isKbReady && notification.link && (
            <p className="text-xs font-medium text-teal-600 dark:text-teal-400 mt-1.5 flex items-center gap-1">
              <Bot className="h-3 w-3" />
              Crea il tuo agente →
            </p>
          )}
        </div>

        {/* Unread indicator */}
        {!notification.isRead && (
          <div className="flex-shrink-0">
            <div className="h-2 w-2 rounded-full bg-blue-500" aria-label="Unread" />
          </div>
        )}
      </div>
    </button>
  );

  if (!seatProposal) return card;

  return (
    <div>
      {card}
      <div className="px-3 pb-3 pl-11">
        <SeatProposalActions
          notification={notification}
          onAnswered={() => {
            if (!notification.isRead) void markAsRead(notification.id);
          }}
        />
      </div>
    </div>
  );
}

// ============================================================================
// Utility Functions
// ============================================================================

function getSeverityConfig(severity: string): {
  icon: React.ComponentType<{ className?: string }> | null;
  color: string;
} {
  switch (severity) {
    case 'success':
      return { icon: CheckCircle2, color: 'text-green-600 dark:text-green-400' };
    case 'info':
      return { icon: Info, color: 'text-blue-600 dark:text-blue-400' };
    case 'warning':
      return { icon: AlertTriangle, color: 'text-yellow-600 dark:text-yellow-400' };
    case 'error':
      return { icon: XCircle, color: 'text-red-600 dark:text-red-400' };
    default:
      return { icon: Info, color: 'text-muted-foreground' };
  }
}

function getTypeIcon(type: string): React.ComponentType<{ className?: string }> {
  switch (type) {
    case 'document_ready':
    case 'rule_spec_generated':
      return FileCheck;
    case 'shared_link_accessed':
      return LinkIcon;
    case 'document_processing_failed':
      return XCircle;
    case 'agent_ready':
      return Bot;
    case 'live_session_seat_proposed':
      return UserPlus;
    case 'game_night_invitation':
    case 'game_night_rsvp_received':
    case 'game_night_cancelled':
    case 'game_night_reminder':
      return Calendar;
    default:
      return Info;
  }
}

/**
 * Resolves a deep link from notification metadata when no explicit link is set.
 * Supports pdf_upload_completed → private game Smart Hub page.
 */
export function getNotificationDeepLink(notification: NotificationDto): string | null {
  if (!notification.metadata) return null;

  try {
    const meta = JSON.parse(notification.metadata) as Record<string, unknown>;

    switch (notification.type) {
      case 'document_ready': {
        const privateGameId = meta.privateGameId as string | undefined;
        if (privateGameId) {
          return `/library/private/${privateGameId}`;
        }
        return null;
      }
      default:
        return null;
    }
  } catch {
    return null;
  }
}

function getRelativeTime(date: Date): string {
  const now = new Date();
  const diffMs = now.getTime() - date.getTime();
  const diffMins = Math.floor(diffMs / 60000);
  const diffHours = Math.floor(diffMins / 60);
  const diffDays = Math.floor(diffHours / 24);

  if (diffMins < 1) return 'Just now';
  if (diffMins < 60) return `${diffMins}m ago`;
  if (diffHours < 24) return `${diffHours}h ago`;
  if (diffDays < 7) return `${diffDays}d ago`;

  // Fallback to date string for older notifications
  return date.toLocaleDateString();
}
