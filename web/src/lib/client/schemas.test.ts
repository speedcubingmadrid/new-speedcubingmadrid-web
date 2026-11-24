import { describe, expect, it } from 'vitest';
import { changePasswordSchema, contactSchema, registerSchema, resetSchema } from './schemas';

const codes = (r: { success: boolean; error?: { issues: { message: string }[] } }) =>
  r.error?.issues.map((i) => i.message) ?? [];

describe('form schemas', () => {
  it('register enforces password length 12..128', () => {
    const base = { firstName: 'Ana', lastName: 'Gil', email: 'a@b.es' };
    expect(registerSchema.safeParse({ ...base, password: 'x'.repeat(11) }).success).toBe(false);
    expect(registerSchema.safeParse({ ...base, password: 'x'.repeat(12) }).success).toBe(true);
    expect(registerSchema.safeParse({ ...base, password: 'x'.repeat(129) }).success).toBe(false);
  });

  it('reset and change-password require matching confirmation', () => {
    const r = resetSchema.safeParse({ newPassword: 'x'.repeat(12), confirm: 'y'.repeat(12) });
    expect(codes(r)).toContain('password_mismatch');
    const c = changePasswordSchema.safeParse({
      currentPassword: 'a',
      newPassword: 'x'.repeat(12),
      confirm: 'x'.repeat(12),
    });
    expect(c.success).toBe(true);
  });

  it('contact validates message bounds, subject and policy', () => {
    const ok = {
      name: 'Ana',
      email: 'a@b.es',
      subject: 'General',
      message: 'Hola, quería preguntar algo.',
      acceptPolicy: true,
    };
    expect(contactSchema.safeParse(ok).success).toBe(true);
    expect(codes(contactSchema.safeParse({ ...ok, message: 'corto' }))).toContain(
      'message_too_short',
    );
    expect(codes(contactSchema.safeParse({ ...ok, message: 'x'.repeat(5001) }))).toContain(
      'message_too_long',
    );
    expect(codes(contactSchema.safeParse({ ...ok, subject: 'Nada' }))).toContain('subject_invalid');
    expect(codes(contactSchema.safeParse({ ...ok, acceptPolicy: false }))).toContain(
      'accept_policy_required',
    );
  });
});
