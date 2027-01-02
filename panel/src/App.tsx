import { Navigate, Route, Routes } from 'react-router';
import { Alert, Anchor, Button, Center, Paper, Stack, Text, Title } from '@mantine/core';
import { sessionState, useLoginMethods, useMe } from './api/client';
import { googleLoginUrl, loginErrorMessage } from './lib/login';
import { ErrorNotice, Loading } from './components/common';
import { ReauthModal } from './components/ReauthModal';
import { Layout } from './components/Layout';
import { DocumentsPage } from './pages/DocumentsPage';
import { ExportPage } from './pages/ExportPage';
import { FilePage } from './pages/FilePage';
import { HomePage } from './pages/HomePage';
import { MembersPage } from './pages/MembersPage';
import { PeoplePage } from './pages/PeoplePage';
import { PrivacyPage } from './pages/PrivacyPage';
import { LegalRecordsPage } from './pages/LegalRecordsPage';
import { SystemPage } from './pages/SystemPage';
import { VatReportPage } from './pages/VatReportPage';
import { LeagueSeasonsPage } from './pages/league/LeagueSeasonsPage';
import { LeagueSeasonPage } from './pages/league/LeagueSeasonPage';
import { FamilyRequestsPage } from './pages/league/FamilyRequestsPage';
import { FamilyRequestPage } from './pages/league/FamilyRequestPage';
import { WcaPendingPage } from './pages/league/WcaPendingPage';
import { GalleriesPage } from './pages/galleries/GalleriesPage';
import { GalleryPage } from './pages/galleries/GalleryPage';

/** Login screen: Google (Workspace account of the association) and, in local development only, the dev form. */
function LoginGate({ expired }: { expired: boolean }) {
  const methods = useLoginMethods();
  const loginError = loginErrorMessage(new URLSearchParams(window.location.search).get('login_error'));
  return (
    <Center mih="100vh" p="md">
      <Paper withBorder shadow="sm" p="xl" maw={440} w="100%">
        <Stack>
          <Title order={2}>Panel de la AMS</Title>
          {loginError ? (
            <Alert color="red" role="alert">
              {loginError}
            </Alert>
          ) : expired ? (
            <Alert color="yellow" role="status">
              Tu sesión ha caducado. Vuelve a entrar para continuar.
            </Alert>
          ) : (
            <Text>Acceso reservado a la junta y a las personas con rol de edición.</Text>
          )}
          {methods.isPending ? <Loading /> : null}
          {methods.isError ? (
            <ErrorNotice error={methods.error} onRetry={() => void methods.refetch()} />
          ) : null}
          {methods.data?.google ? (
            <>
              <Button
                component="a"
                href={googleLoginUrl(window.location.pathname, window.location.search)}
                size="md"
              >
                Entrar con Google
              </Button>
              <Text size="sm" c="dimmed">
                Usa tu cuenta @speedcubingmadrid.org.
              </Text>
            </>
          ) : null}
          {methods.data?.devLogin ? (
            <Button component="a" href="/api/dev/admin-login" size="md" variant="default">
              Entrar (desarrollo)
            </Button>
          ) : null}
          {methods.data && !methods.data.google && !methods.data.devLogin ? (
            <Text size="sm" c="dimmed">
              El acceso al panel todavía no está configurado en este entorno.
            </Text>
          ) : null}
          <Anchor href="/" size="sm">
            Volver a la web
          </Anchor>
        </Stack>
      </Paper>
    </Center>
  );
}

export function App() {
  const me = useMe();

  if (me.isPending) return <Loading />;
  if (me.isError) {
    return (
      <Center mih="100vh" p="md">
        <ErrorNotice error={me.error} onRetry={() => void me.refetch()} />
      </Center>
    );
  }
  if (me.data === null) return <LoginGate expired={sessionState.seen} />;

  const admin = me.data;
  const isBoard = admin.roles.includes('board');
  return (
    <Layout me={admin}>
      <ReauthModal />
      <Routes>
        <Route index element={<HomePage me={admin} />} />
        {isBoard ? (
          <>
            <Route path="personas" element={<PeoplePage />} />
            <Route path="socios" element={<MembersPage />} />
            <Route path="ficha/:id" element={<FilePage />} />
            <Route path="documentos-socios" element={<DocumentsPage />} />
            <Route path="exportar" element={<ExportPage />} />
            <Route path="informe-iva" element={<VatReportPage />} />
            <Route path="liga" element={<LeagueSeasonsPage />} />
            <Route path="liga/:id" element={<LeagueSeasonPage />} />
            <Route path="liga/familiares" element={<FamilyRequestsPage />} />
            <Route path="liga/familiares/:id" element={<FamilyRequestPage />} />
            <Route path="liga/sin-wca" element={<WcaPendingPage />} />
            <Route path="privacidad" element={<PrivacyPage />} />
            <Route path="registros-legales" element={<LegalRecordsPage />} />
            <Route path="sistema" element={<SystemPage />} />
          </>
        ) : null}
        <Route path="galerias" element={<GalleriesPage />} />
        <Route path="galerias/:id" element={<GalleryPage />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </Layout>
  );
}
