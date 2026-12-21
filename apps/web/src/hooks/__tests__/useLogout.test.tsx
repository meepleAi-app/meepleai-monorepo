/**
 * useLogout — «Esci» for the avatar menu and the «Tu» page (#5464, stage 4).
 */

import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const mockPush = vi.fn();
vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: mockPush }),
}));

const mockLogoutAction = vi.fn();
vi.mock('@/actions/auth', () => ({
  logoutAction: () => mockLogoutAction(),
}));

import { useLogout } from '../useLogout';

describe('useLogout', () => {
  beforeEach(() => {
    mockPush.mockReset();
    mockLogoutAction.mockReset();
  });

  it('non fa nulla finché non lo si chiama', () => {
    const { result } = renderHook(() => useLogout());

    expect(result.current.isPending).toBe(false);
    expect(mockLogoutAction).not.toHaveBeenCalled();
    expect(mockPush).not.toHaveBeenCalled();
  });

  it('logout() chiama logoutAction e, se riesce, porta a /login', async () => {
    mockLogoutAction.mockResolvedValue({ success: true });
    const { result } = renderHook(() => useLogout());

    act(() => result.current.logout());

    await waitFor(() => expect(mockPush).toHaveBeenCalledWith('/login'));
    expect(mockLogoutAction).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(result.current.isPending).toBe(false));
  });

  it('se logoutAction non riesce non porta a /login', async () => {
    mockLogoutAction.mockResolvedValue({ success: false });
    const { result } = renderHook(() => useLogout());

    act(() => result.current.logout());

    await waitFor(() => expect(mockLogoutAction).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(result.current.isPending).toBe(false));
    expect(mockPush).not.toHaveBeenCalled();
  });

  it('isPending è vero finché logoutAction non ha risposto, poi torna falso', async () => {
    let finish: (value: { success: boolean }) => void = () => {};
    mockLogoutAction.mockReturnValue(
      new Promise<{ success: boolean }>(resolve => {
        finish = resolve;
      })
    );
    const { result } = renderHook(() => useLogout());

    act(() => result.current.logout());
    await waitFor(() => expect(result.current.isPending).toBe(true));
    expect(mockPush).not.toHaveBeenCalled();

    await act(async () => {
      finish({ success: true });
    });

    await waitFor(() => expect(result.current.isPending).toBe(false));
    expect(mockPush).toHaveBeenCalledWith('/login');
  });
});
