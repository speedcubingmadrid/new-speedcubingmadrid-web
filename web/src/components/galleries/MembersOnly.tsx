import { Alert } from '../ui';

export function MembersOnly() {
  return (
    <Alert kind="info">
      <p>Las galerías son solo para socios y socias.</p>
      <p>
        <a className="btn" href="/hazte-socio">
          Hazte socio
        </a>
      </p>
    </Alert>
  );
}
