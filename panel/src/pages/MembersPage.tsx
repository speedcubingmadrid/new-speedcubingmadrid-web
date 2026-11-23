import { useState } from "react";
import { Link } from "react-router";
import {
  Anchor,
  Badge,
  Button,
  Group,
  Select,
  Stack,
  Table,
  Text,
  TextInput,
  Title,
} from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { PAGE_SIZE, useMembers } from "../api/client";
import type { MemberFilters } from "../api/types";
import { ErrorNotice, Loading, Pager } from "../components/common";
import {
  ORIGIN_FILTER_OPTIONS,
  STATE_FILTER_OPTIONS,
  formatDate,
  fullName,
  originLabel,
  stateLabel,
} from "../lib/format";

const EMPTY: MemberFilters = {
  q: "",
  state: "",
  origin: "",
  minor: "",
  joinedFrom: "",
  joinedTo: "",
};

export function MembersPage() {
  const [filters, setFilters] = useState<MemberFilters>(EMPTY);
  const [debouncedQ] = useDebouncedValue(filters.q.trim(), 300);
  const [page, setPage] = useState(1);
  const members = useMembers({ ...filters, q: debouncedQ }, page);

  const update = (patch: Partial<MemberFilters>) => {
    setFilters((current) => ({ ...current, ...patch }));
    setPage(1);
  };

  return (
    <Stack>
      <Title order={2}>Socios</Title>
      <Group align="flex-end" gap="sm">
        <TextInput
          label="Buscar"
          value={filters.q}
          onChange={(e) => update({ q: e.currentTarget.value })}
        />
        <Select
          label="Estado"
          data={STATE_FILTER_OPTIONS}
          value={filters.state || null}
          onChange={(v) => update({ state: v ?? "" })}
          clearable
          placeholder="Todos"
        />
        <Select
          label="Origen"
          data={ORIGIN_FILTER_OPTIONS}
          value={filters.origin || null}
          onChange={(v) => update({ origin: v ?? "" })}
          clearable
          placeholder="Todos"
        />
        <Select
          label="Edad"
          data={[
            { value: "true", label: "Menores" },
            { value: "false", label: "Mayores de edad" },
          ]}
          value={filters.minor || null}
          onChange={(v) => update({ minor: v ?? "" })}
          clearable
          placeholder="Todas"
        />
        <TextInput
          label="Alta desde"
          type="date"
          value={filters.joinedFrom}
          onChange={(e) => update({ joinedFrom: e.currentTarget.value })}
        />
        <TextInput
          label="Alta hasta"
          type="date"
          value={filters.joinedTo}
          onChange={(e) => update({ joinedTo: e.currentTarget.value })}
        />
        <Button
          variant="default"
          onClick={() => {
            setFilters(EMPTY);
            setPage(1);
          }}
        >
          Limpiar
        </Button>
      </Group>

      {members.isPending ? (
        <Loading />
      ) : members.isError ? (
        <ErrorNotice
          error={members.error}
          onRetry={() => void members.refetch()}
        />
      ) : (
        <>
          <Table.ScrollContainer minWidth={900}>
            <Table striped highlightOnHover>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Nombre</Table.Th>
                  <Table.Th>Usuario</Table.Th>
                  <Table.Th>Correo</Table.Th>
                  <Table.Th>Estado</Table.Th>
                  <Table.Th>Socio desde</Table.Th>
                  <Table.Th>Socio hasta</Table.Th>
                  <Table.Th>Renueva</Table.Th>
                  <Table.Th>Menor</Table.Th>
                  <Table.Th>Origen</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {members.data.items.map((m) => (
                  <Table.Tr key={m.accountId}>
                    <Table.Td>
                      <Anchor component={Link} to={`/ficha/${m.accountId}`}>
                        {fullName(m)}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>{m.username}</Table.Td>
                    <Table.Td>{m.email}</Table.Td>
                    <Table.Td>
                      <Badge variant="light">{stateLabel(m.state)}</Badge>
                    </Table.Td>
                    <Table.Td>{formatDate(m.memberSince)}</Table.Td>
                    <Table.Td>{formatDate(m.memberUntil)}</Table.Td>
                    <Table.Td>{m.renewsAutomatically ? "Sí" : "No"}</Table.Td>
                    <Table.Td>{m.isMinor ? "Sí" : "No"}</Table.Td>
                    <Table.Td>{originLabel(m.origin)}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
          {members.data.items.length === 0 ? (
            <Text c="dimmed">No hay resultados.</Text>
          ) : null}
          <Pager
            page={page}
            pageSize={PAGE_SIZE}
            total={members.data.total}
            onChange={setPage}
          />
        </>
      )}
    </Stack>
  );
}
