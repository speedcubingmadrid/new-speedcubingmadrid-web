import { useState } from "react";
import {
  Alert,
  Badge,
  Button,
  Group,
  Modal,
  NativeSelect,
  Stack,
  Table,
  Text,
  Textarea,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useDeletionRequests,
  useRequestDetail,
  useResolveRequest,
  type DeletionRequestItem,
  type RequestStatusFilter,
} from "../api/privacy";
import { ErrorNotice, Loading } from "../components/common";
import { EraseAccountModal } from "../components/EraseAccountModal";
import { errorMessage } from "../lib/errors";
import { formatDateTime } from "../lib/format";
import { OUTCOME_LABEL, canErase, requesterName } from "../lib/privacy";

function ReasonModal({ id, onClose }: { id: string | null; onClose: () => void }) {
  const detail = useRequestDetail(id);
  return (
    <Modal opened={id !== null} onClose={onClose} title="Motivo de la solicitud" centered>
      {detail.isPending ? <Loading /> : null}
      {detail.isError ? <ErrorNotice error={detail.error} /> : null}
      {detail.data ? (
        <Stack>
          <Text style={{ whiteSpace: "pre-wrap" }}>{detail.data.reason ?? "La persona no indicó motivo."}</Text>
          <Text size="xs" c="dimmed">
            Se ha registrado que has leído este texto.
          </Text>
        </Stack>
      ) : null}
    </Modal>
  );
}

function ResolveModal({ item, onClose }: { item: DeletionRequestItem | null; onClose: () => void }) {
  const resolve = useResolveRequest();
  const [outcome, setOutcome] = useState<"rejected" | "handled">("rejected");
  const [note, setNote] = useState("");

  const submit = () => {
    if (!item) return;
    resolve.mutate(
      { id: item.id, outcome, note },
      {
        onSuccess: () => {
          notifications.show({ color: "green", message: "Solicitud cerrada." });
          setNote("");
          onClose();
        },
      },
    );
  };

  return (
    <Modal opened={item !== null} onClose={onClose} title="Cerrar la solicitud sin borrar" centered>
      <Stack>
        <NativeSelect
          label="Resultado"
          value={outcome}
          onChange={(e) => setOutcome(e.currentTarget.value as "rejected" | "handled")}
          data={[
            { value: "rejected", label: "Rechazada (hay una obligación legal de conservar)" },
            { value: "handled", label: "Atendida sin borrar la cuenta" },
          ]}
        />
        <Textarea
          label="Nota interna (sin datos personales)"
          value={note}
          maxLength={500}
          onChange={(e) => setNote(e.currentTarget.value)}
        />
        {resolve.isError ? <Alert color="red">{errorMessage(resolve.error)}</Alert> : null}
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose} disabled={resolve.isPending}>
            Cancelar
          </Button>
          <Button onClick={submit} loading={resolve.isPending}>
            Cerrar solicitud
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/** "Privacidad": data-deletion requests of members and the erasure of accounts (board only). */
export function PrivacyPage() {
  const [status, setStatus] = useState<RequestStatusFilter>("open");
  const list = useDeletionRequests(status);
  const [reasonId, setReasonId] = useState<string | null>(null);
  const [resolving, setResolving] = useState<DeletionRequestItem | null>(null);
  const [erasing, setErasing] = useState<DeletionRequestItem | null>(null);

  return (
    <Stack>
      <Title order={2}>Privacidad</Title>
      <Text c="dimmed">
        Solicitudes de borrado de datos. La respuesta debe darse sin demora injustificada y, como mucho, en un mes.
      </Text>
      <NativeSelect
        label="Mostrar"
        w={220}
        value={status}
        onChange={(e) => setStatus(e.currentTarget.value as RequestStatusFilter)}
        data={[
          { value: "open", label: "Pendientes" },
          { value: "handled", label: "Resueltas" },
          { value: "all", label: "Todas" },
        ]}
      />
      {list.isPending ? <Loading /> : null}
      {list.isError ? <ErrorNotice error={list.error} onRetry={() => void list.refetch()} /> : null}
      {list.data && list.data.length === 0 ? <Text>No hay solicitudes.</Text> : null}
      {list.data && list.data.length > 0 ? (
        <Table.ScrollContainer minWidth={640}>
          <Table striped>
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Persona</Table.Th>
                <Table.Th>Solicitada</Table.Th>
                <Table.Th>Estado</Table.Th>
                <Table.Th>Acciones</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {list.data.map((item) => (
                <Table.Tr key={item.id}>
                  <Table.Td>
                    {requesterName(item)}
                    {item.username && !item.accountErased ? (
                      <Text size="xs" c="dimmed">
                        {item.username}
                      </Text>
                    ) : null}
                  </Table.Td>
                  <Table.Td>{formatDateTime(item.requestedAt)}</Table.Td>
                  <Table.Td>
                    {item.status === "open" ? (
                      <Badge color="yellow">Pendiente</Badge>
                    ) : (
                      <Badge color="gray">{OUTCOME_LABEL[item.outcome ?? "handled"]}</Badge>
                    )}
                  </Table.Td>
                  <Table.Td>
                    <Group gap="xs">
                      {item.hasReason ? (
                        <Button size="xs" variant="light" onClick={() => setReasonId(item.id)}>
                          Ver motivo
                        </Button>
                      ) : null}
                      {item.status === "open" ? (
                        <Button size="xs" variant="default" onClick={() => setResolving(item)}>
                          Cerrar sin borrar
                        </Button>
                      ) : null}
                      {canErase(item) ? (
                        <Button size="xs" color="red" onClick={() => setErasing(item)}>
                          Borrar cuenta
                        </Button>
                      ) : null}
                    </Group>
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      ) : null}
      <ReasonModal id={reasonId} onClose={() => setReasonId(null)} />
      <ResolveModal item={resolving} onClose={() => setResolving(null)} />
      <EraseAccountModal
        key={erasing?.id ?? "none"}
        target={erasing}
        defaultReason="Solicitud de la persona interesada"
        onClose={() => setErasing(null)}
      />
    </Stack>
  );
}
