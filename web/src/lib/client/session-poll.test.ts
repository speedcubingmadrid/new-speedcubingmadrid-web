import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiRequestError } from './http';
import { pollSessionStatus, type SessionStatus } from './session-poll';

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  vi.useRealTimers();
});

describe('pollSessionStatus', () => {
  it('stops at the first conclusive status, asking every 2 s', async () => {
    const answers: SessionStatus[] = ['processing', 'processing', 'member'];
    const fetchStatus = vi.fn(async () => answers.shift()!);
    const result = pollSessionStatus({ fetchStatus });
    await vi.advanceTimersByTimeAsync(4000);
    expect(await result).toBe('member');
    expect(fetchStatus).toHaveBeenCalledTimes(3);
  });

  it('times out after 30 s of processing', async () => {
    const fetchStatus = vi.fn(async (): Promise<SessionStatus> => 'processing');
    const result = pollSessionStatus({ fetchStatus });
    await vi.advanceTimersByTimeAsync(30000);
    expect(await result).toBe('timeout');
    expect(fetchStatus).toHaveBeenCalledTimes(16); // t = 0, 2, ... 30 s
  });

  it('keeps trying after network errors but stops on 401 and 404', async () => {
    let calls = 0;
    const flaky = pollSessionStatus({
      fetchStatus: async () => {
        calls += 1;
        if (calls === 1) throw new ApiRequestError(0);
        return 'member';
      },
    });
    await vi.advanceTimersByTimeAsync(2000);
    expect(await flaky).toBe('member');

    const denied = pollSessionStatus({
      fetchStatus: async () => {
        throw new ApiRequestError(401);
      },
    });
    expect(await denied).toBe('unauthorized');
    const missing = pollSessionStatus({
      fetchStatus: async () => {
        throw new ApiRequestError(404, { code: 'not_found' });
      },
    });
    expect(await missing).toBe('not_found');
  });

  it('returns open and expired as they are', async () => {
    expect(await pollSessionStatus({ fetchStatus: async () => 'open' })).toBe('open');
    expect(await pollSessionStatus({ fetchStatus: async () => 'expired' })).toBe('expired');
  });

  it('stops when aborted', async () => {
    const controller = new AbortController();
    controller.abort();
    const fetchStatus = vi.fn(async (): Promise<SessionStatus> => 'processing');
    expect(await pollSessionStatus({ fetchStatus, signal: controller.signal })).toBe('timeout');
    expect(fetchStatus).not.toHaveBeenCalled();
  });
});
