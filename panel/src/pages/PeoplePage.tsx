import { useState } from "react";
import { Link } from "react-router";
import {
  Anchor,
  Badge,
  Stack,
  Table,
  Text,
  TextInput,
  Title,
} from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { PAGE_SIZE, usePeople } from "../api/client";
import { ErrorNotice, Loading, Pager } from "../components/common";
import { formatDate, fullName } from "../lib/format";
import { roleLabel } from "../lib/roles";

export function PeoplePage() {
  const [text, setText] = useState("");
  const [q] = useDebouncedValue(text.trim(), 300);
  const [page, setPage] = useState(1);
  const people = usePeople(q, page);

  return (
    <Stack>
      <Title order={2}>Personas</Title>
      <TextInput
        label="Buscar"
        description="Nombre, correo, usuario o WCA ID"
        value={text}
        onChange={(e) => {
          setText(e.currentTarget.value);
          setPage(1);
        }}
        maw={420}
      />
      {people.isPending ? (
        <Loading />
      ) : people.isError ? (
        <ErrorNotice
          error={people.error}
          onRetry={() => void people.refetch()}
        />
      ) : (
        <>
          <Table.ScrollContainer minWidth={720}>
            <Table striped highlightOnHover>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Nombre</Table.Th>
                  <Table.Th>Usuario</Table.Th>
                  <Table.Th>Correo</Table.Th>
                  <Table.Th>WCA ID</Table.Th>
                  <Table.Th>Roles en la web</Table.Th>
                  <Table.Th>Alta</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {people.data.items.map((p) => (
                  <Table.Tr key={p.accountId}>
                    <Table.Td>
                      <Anchor component={Link} to={`/ficha/${p.accountId}`}>
                        {fullName(p)}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>{p.username}</Table.Td>
                    <Table.Td>
                      {p.email}{" "}
                      {p.emailConfirmed ? null : (
                        <Badge color="yellow" size="xs">
                          sin confirmar
                        </Badge>
                      )}
                    </Table.Td>
                    <Table.Td>{p.wcaId ?? "—"}</Table.Td>
                    <Table.Td>
                      {p.roles.map((r) => (
                        <Badge key={r} size="xs" mr={4}>
                          {roleLabel(r)}
                        </Badge>
                      ))}
                    </Table.Td>
                    <Table.Td>{formatDate(p.createdAt)}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
          {people.data.items.length === 0 ? (
            <Text c="dimmed">No hay resultados.</Text>
          ) : null}
          <Pager
            page={page}
            pageSize={PAGE_SIZE}
            total={people.data.total}
            onChange={setPage}
          />
        </>
      )}
    </Stack>
  );
}
