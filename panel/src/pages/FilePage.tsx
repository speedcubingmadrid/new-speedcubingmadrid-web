import { Link, useParams } from "react-router";
import { Anchor, Group, Stack, Tabs, Text, Title } from "@mantine/core";
import { useMemberFile, usePerson } from "../api/client";
import { ErrorNotice, Loading } from "../components/common";
import { fullName } from "../lib/format";
import { EraseSection } from "./file/EraseSection";
import { HistorySection } from "./file/HistorySection";
import { MembershipSection } from "./file/MembershipSection";
import { PersonSection } from "./file/PersonSection";
import { RolesSection } from "./file/RolesSection";
import { SecuritySection } from "./file/SecuritySection";
import { GuardianshipsSection } from "./file/GuardianshipsSection";

/** Person file: identity part (Identity module), membership part (Membership module) and the "Historial" tab (Audit module). */
export function FilePage() {
  const { id = "" } = useParams();
  const person = usePerson(id);
  const member = useMemberFile(id);

  if (person.isPending) return <Loading />;
  if (person.isError)
    return (
      <ErrorNotice error={person.error} onRetry={() => void person.refetch()} />
    );

  return (
    <Stack gap="lg">
      <Group justify="space-between">
        <Title order={2}>{fullName(person.data)}</Title>
        <Anchor component={Link} to="/personas" size="sm">
          Volver a personas
        </Anchor>
      </Group>
      <Tabs defaultValue="ficha" keepMounted={false}>
        <Tabs.List>
          <Tabs.Tab value="ficha">Ficha</Tabs.Tab>
          <Tabs.Tab value="historial">Historial</Tabs.Tab>
        </Tabs.List>
        <Tabs.Panel value="ficha" pt="md">
          <Stack gap="lg">
            <PersonSection person={person.data} />
            <RolesSection
              key={person.data.roles.join(",")}
              person={person.data}
            />
            <SecuritySection person={person.data} />
            <GuardianshipsSection person={person.data} />
            {member.isPending ? (
              <Loading />
            ) : member.isError ? (
              <ErrorNotice
                error={member.error}
                onRetry={() => void member.refetch()}
              />
            ) : (
              <MembershipSection accountId={id} file={member.data} />
            )}
            <EraseSection person={person.data} />
          </Stack>
        </Tabs.Panel>
        <Tabs.Panel value="historial" pt="md">
          <HistorySection accountId={id} />
        </Tabs.Panel>
      </Tabs>
      <Text size="xs" c="dimmed">
        Identificador: {id}
      </Text>
    </Stack>
  );
}
