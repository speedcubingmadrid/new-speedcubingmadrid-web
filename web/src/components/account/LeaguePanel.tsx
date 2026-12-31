// "Mi cuenta → Liga": division, position and points in the current season, the result of each competition, and the
// Familiares requests.
// docs/functional/league.md "Mi cuenta".
import { Alert } from '../ui';
import { formatDate } from '../../lib/members';
import { categoryText, divisionLabel, notParticipatingText, zoneText, type MyLeague } from '../../lib/client/my-league';
import FamilyRequest from './FamilyRequest';
import { useResource } from './hooks';

export default function LeaguePanel() {
  const league = useResource<MyLeague>('/api/me/league');
  if (league.loading && !league.data) return <p>Cargando…</p>;
  if (league.error) return <Alert kind="error">{league.error}</Alert>;
  const data = league.data;
  if (!data) return null;

  const standingsHref = data.track === 'family' ? '/liga/familiares' : '/liga';
  if (data.status !== 'participating') {
    return (
      <section aria-labelledby="liga-title">
        <h2 id="liga-title">Liga AMS</h2>
        {data.season && <p>{data.season.name}</p>}
        <p>{notParticipatingText(data.status)}</p>
        <p>
          <a href="/liga">Ver la clasificación</a>
        </p>
        {data.family && <FamilyRequest family={data.family} onChange={league.reload} />}
      </section>
    );
  }

  const zone = zoneText(data);
  return (
    <section aria-labelledby="liga-title">
      <h2 id="liga-title">{data.season?.name ?? 'Liga AMS'}</h2>
      <dl className="readonly-list">
        <dt>División</dt>
        <dd>{divisionLabel(data)}</dd>
        <dt>Puesto</dt>
        <dd>
          {data.rank ?? '—'}
          {data.divisionSize ? ` de ${data.divisionSize}` : ''}
          {data.tied ? ' (empate)' : ''}
        </dd>
        <dt>Puntos</dt>
        <dd>{data.points ?? 0}</dd>
      </dl>
      {zone && <p>{zone}</p>}
      <h3>Mis competiciones</h3>
      {data.results.length === 0 ? (
        <p>Todavía no has puntuado en ninguna competición de esta temporada.</p>
      ) : (
        <table>
            <thead>
              <tr>
                <th scope="col">Competición</th>
                <th scope="col">Fecha</th>
                <th scope="col">Categoría</th>
                <th scope="col">SOR</th>
                <th scope="col">Puesto</th>
                <th scope="col">Puntos</th>
              </tr>
            </thead>
            <tbody>
              {data.results.map((r) => (
                <tr key={r.competitionId}>
                  <th scope="row">
                    <a href={`${standingsHref}?competicion=${encodeURIComponent(r.competitionId)}`}>{r.name}</a>
                  </th>
                  <td>{formatDate(r.startDate)}</td>
                  <td>{categoryText(r.category)}</td>
                  <td>{r.sor}</td>
                  <td>
                    {r.position}
                    {r.tied ? ' (empate)' : ''}
                  </td>
                  <td>{r.points}</td>
                </tr>
              ))}
            </tbody>
          </table>
      )}
      <p>
        <a href={standingsHref}>Ver la clasificación completa</a>
      </p>
      {data.family && <FamilyRequest family={data.family} onChange={league.reload} />}
    </section>
  );
}
