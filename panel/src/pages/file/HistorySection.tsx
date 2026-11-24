import { useState } from "react";
import { Stack, Table, Text } from "@mantine/core";
import { useHistory } from "../../api/client";
import { ErrorNotice, Loading, Pager } from "../../components/common";
import {
  auditActionLabel,
  auditDetail,
  formatDateTime,
} from "../../lib/format";

/** "Historial" tab: audit and sensitive-access rows about this person (never the sensitive values themselves). */
export function HistorySection({ accountId }: { accountId: string }) {
  const [page, setPage] = useState(1);
  const history = useHistory(accountId, page);

  if (history.isPending) return <Loading />;
  if (history.isError)
    return (
      <ErrorNotice
        error={history.error}
        onRetry={() => void history.refetch()}
      />
    );
  const { items, pageSize, total } = history.data;
  if (total === 0)
    return (
      <Text c="dimmed">No hay actividad registrada sobre esta persona.</Text>
    );

  return (
    <Stack>
      <Table.ScrollContainer minWidth={700}>
        <Table striped>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Fecha</Table.Th>
              <Table.Th>Quién</Table.Th>
              <Table.Th>Acción</Table.Th>
              <Table.Th>Detalle</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((row) => (
              <Table.Tr key={row.id}>
                <Table.Td>{formatDateTime(row.occurredAt)}</Table.Td>
                <Table.Td>{row.actorEmail ?? "Sistema"}</Table.Td>
                <Table.Td>{auditActionLabel(row.action)}</Table.Td>
                <Table.Td>{auditDetail(row.data)}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      <Pager page={page} pageSize={pageSize} total={total} onChange={setPage} />
    </Stack>
  );
}
