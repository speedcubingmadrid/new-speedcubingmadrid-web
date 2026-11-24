import { Navigate, Route, Routes } from 'react-router';
import { Alert, Anchor, Button, Center, Paper, Stack, Text, Title } from '@mantine/core';
import { sessionState, useMe } from './api/client';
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
import { SystemPage } from './pages/SystemPage';

/** Login screen. Google sign-in arrives with M2.9; until then only the development login exists. */
function LoginGate({ expired }: { expired: boolean }) {
  return (
    <Center mih="100vh" p="md">
      <Paper withBorder shadow="sm" p="xl" maw={440} w="100%">
        <Stack>
          <Title order={2}>Panel de la AMS</Title>
          {expired ? (
            <Alert color="yellow" role="status">
              Tu sesión ha caducado. Vuelve a entrar para continuar.
            </Alert>
          ) : (
            <Text>Acceso reservado a la junta y a las personas con rol de edición.</Text>
          )}
          <Button component="a" href="/api/dev/admin-login" size="md">
            Entrar (desarrollo)
          </Button>
          <Text size="sm" c="dimmed">
            El acceso con Google llegará más adelante. El acceso de desarrollo solo existe en entornos de
            prueba.
          </Text>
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
            <Route path="privacidad" element={<PrivacyPage />} />
            <Route path="sistema" element={<SystemPage />} />
          </>
        ) : null}
        <Route path="*" element={<Navigate to="/" replace />} />
      </Routes>
    </Layout>
  );
}
