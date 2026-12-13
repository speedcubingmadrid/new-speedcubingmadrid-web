import { describe, expect, it, vi } from 'vitest';
import { ApiRequestError } from './http';
import { SIGNED_OUT_URL, signOut } from './sign-out';

const deps = (post: () => Promise<unknown>) => ({ post, reset: vi.fn(), navigate: vi.fn() });

describe('signOut', () => {
  it('posts, forgets the session caches and goes to the sign-in page', async () => {
    const d = deps(vi.fn().mockResolvedValue(undefined));
    await signOut(d);
    expect(d.post).toHaveBeenCalledOnce();
    expect(d.reset).toHaveBeenCalledOnce();
    expect(d.navigate).toHaveBeenCalledWith(SIGNED_OUT_URL);
  });

  it('treats an expired session (401) as already signed out', async () => {
    const d = deps(vi.fn().mockRejectedValue(new ApiRequestError(401)));
    await signOut(d);
    expect(d.navigate).toHaveBeenCalledWith(SIGNED_OUT_URL);
  });

  it('keeps the person signed in when the request fails', async () => {
    const d = deps(vi.fn().mockRejectedValue(new ApiRequestError(0)));
    await expect(signOut(d)).rejects.toBeInstanceOf(ApiRequestError);
    expect(d.reset).not.toHaveBeenCalled();
    expect(d.navigate).not.toHaveBeenCalled();
  });
});
