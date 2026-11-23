import ConsentsForm from './ConsentsForm';

export default function ConsentsPanel() {
  return (
    <section aria-labelledby="consent-title" className="account-section">
      <h2 id="consent-title">Consentimientos</h2>
      <p>Puedes cambiar tus respuestas cuando quieras. Guardamos el historial de tus decisiones.</p>
      <ConsentsForm />
    </section>
  );
}
