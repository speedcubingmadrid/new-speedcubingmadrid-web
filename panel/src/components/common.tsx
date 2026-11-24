import { Component, type ErrorInfo, type ReactNode } from 'react';
import { Alert, Button, Center, Group, Loader, Pagination, Stack, Text } from '@mantine/core';
import { errorMessage } from '../lib/errors';
import { pageCount } from '../lib/format';

export function Loading() {
  return (
    <Center py="xl">
      <Loader aria-label="Cargando" />
    </Center>
  );
}

export function ErrorNotice({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  return (
    <Alert color="red" title="No se ha podido cargar" role="alert">
      <Stack gap="xs" align="flex-start">
        <Text size="sm">{errorMessage(error)}</Text>
        {onRetry ? (
          <Button size="xs" variant="light" onClick={onRetry}>
            Reintentar
          </Button>
        ) : null}
      </Stack>
    </Alert>
  );
}

interface PagerProps {
  page: number;
  pageSize: number;
  total: number;
  onChange: (page: number) => void;
}

/** Server-side paging footer ("N resultados" + page buttons). */
export function Pager({ page, pageSize, total, onChange }: PagerProps) {
  return (
    <Group justify="space-between" mt="md">
      <Text size="sm" c="dimmed">
        {total === 1 ? '1 resultado' : `${total} resultados`}
      </Text>
      <Pagination value={page} total={pageCount(total, pageSize)} onChange={onChange} />
    </Group>
  );
}

interface BoundaryState {
  error: unknown;
}

export class ErrorBoundary extends Component<{ children: ReactNode }, BoundaryState> {
  override state: BoundaryState = { error: null };

  static getDerivedStateFromError(error: unknown): BoundaryState {
    return { error };
  }

  override componentDidCatch(error: unknown, info: ErrorInfo) {
    console.error('Panel error', error, info.componentStack);
  }

  override render() {
    if (this.state.error === null) return this.props.children;
    return (
      <Center py="xl">
        <Alert color="red" title="Algo ha fallado" role="alert">
          <Stack gap="xs" align="flex-start">
            <Text size="sm">Se ha producido un error en el panel. Recarga la página.</Text>
            <Button size="xs" onClick={() => window.location.reload()}>
              Recargar
            </Button>
          </Stack>
        </Alert>
      </Center>
    );
  }
}
