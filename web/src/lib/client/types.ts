// Hand-written DTOs for the account endpoints (TODO: replace with the generated OpenAPI client).

export interface Me {
  id: string;
  username: string;
  firstName: string;
  lastName: string;
  loginEmail: string;
  emailConfirmed: boolean;
  contactEmail: string | null;
  birthDate: string | null;
  wcaId: string | null;
  createdAt: string;
  twoFactorEnabled?: boolean;
  /** False for a child account without its own sign-in (managed by its guardians). */
  hasOwnAccess?: boolean;
  /** While a guardian acts on a child's account: the guardian (the account shown is the child's). */
  actor?: { accountId: string; firstName: string; lastName: string } | null;
  /** "Tengo hijos" ticked, or the account tutors someone: "Hijos y tutores" is shown. */
  hasChildren?: boolean;
  /** Someone tutors this account. */
  hasGuardians?: boolean;
}

export interface TwoFactorRequired {
  status: '2fa_required';
  /** Short-lived (5 min) proof that the password was right; sent with the code to `/api/auth/login/2fa`. */
  ticket: string;
  expiresInSeconds: number;
}

export type LoginResult = LoginResponse | TwoFactorRequired;

export interface TwoFactorStatus {
  enabled: boolean;
  recoveryCodesRemaining: number;
}

export interface TwoFactorSetup {
  secret: string;
  otpAuthUri: string;
}

export interface RecoveryCodes {
  recoveryCodes: string[];
}

export interface LoginResponse {
  me: Me;
  returnUrl: string;
}

export interface SessionInfo {
  id: string;
  createdAt: string;
  lastSeenAt: string;
  userAgent: string | null;
  current: boolean;
}

export interface GuardianData {
  fullName: string;
  nif: string | null;
  email: string;
  phone: string | null;
}

export interface Profile {
  nif: string | null;
  phone: string | null;
  /** `yyyy-MM-dd`; can be set once (later changes answer `birth_date_locked`). */
  birthDate: string | null;
  isMinor: boolean;
  isUnder14: boolean;
  profileComplete: boolean;
  guardian: GuardianData | null;
  guardianDecisionPending: boolean;
}

export type ConsentType = 'data_processing' | 'telegram' | 'photos' | 'publish_data' | 'newsletter';

export interface Consent {
  type: ConsentType;
  granted: boolean | null;
  textVersion: string;
  text: string;
  givenAt: string | null;
  givenByGuardian: boolean;
  required: boolean;
  editableByUser: boolean;
}

export interface StatusResponse {
  status: string;
}
