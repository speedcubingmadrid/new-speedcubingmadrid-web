import { useState } from "react";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm, type UseFormReturn } from "react-hook-form";
import {
  Alert,
  Anchor,
  Badge,
  Button,
  Card,
  Group,
  Modal,
  NativeSelect,
  SimpleGrid,
  Stack,
  Table,
  Text,
  TextInput,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useCreateLink,
  useDeleteLink,
  useMemberLinks,
  useUpdateLink,
} from "../api/client";
import type { MemberLink } from "../api/types";
import { ErrorNotice, Loading } from "../components/common";
import { ConfirmDialog } from "../components/dialogs";
import {
  CATEGORY_OPTIONS,
  categoryLabel,
  linkSchema,
  type LinkForm,
} from "../lib/documents";
import { errorMessage } from "../lib/errors";

const EMPTY: LinkForm = { title: "", category: "actas", url: "" };

function LinkFields({
  form,
  autoFocus,
}: {
  form: UseFormReturn<LinkForm>;
  autoFocus?: boolean;
}) {
  const {
    register,
    formState: { errors },
  } = form;
  return (
    <>
      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <TextInput
          label="Título"
          data-autofocus={autoFocus || undefined}
          error={errors.title?.message}
          {...register("title")}
        />
        <NativeSelect
          label="Categoría"
          data={CATEGORY_OPTIONS}
          error={errors.category?.message}
          {...register("category")}
        />
      </SimpleGrid>
      <TextInput
        label="Enlace de Google Drive"
        placeholder="https://drive.google.com/drive/folders/..."
        error={errors.url?.message}
        {...register("url")}
      />
    </>
  );
}

function EditLinkModal({
  link,
  onClose,
}: {
  link: MemberLink | null;
  onClose: () => void;
}) {
  const update = useUpdateLink();
  const form = useForm<LinkForm>({
    resolver: zodResolver(linkSchema),
    values: link
      ? { title: link.title, category: link.category, url: link.url }
      : EMPTY,
  });

  return (
    <Modal
      opened={link !== null}
      onClose={onClose}
      title="Editar enlace"
      centered
    >
      <form
        noValidate
        onSubmit={(e) =>
          void form.handleSubmit((values) => {
            if (!link) return;
            update.mutate(
              { id: link.id, values },
              {
                onSuccess: () => {
                  notifications.show({
                    color: "green",
                    message: "Enlace actualizado.",
                  });
                  onClose();
                },
              },
            );
          })(e)
        }
      >
        <Stack>
          <LinkFields form={form} autoFocus />
          {update.isError ? (
            <Alert color="red" role="alert">
              {errorMessage(update.error)}
            </Alert>
          ) : null}
          <Group justify="flex-end">
            <Button
              variant="default"
              onClick={onClose}
              disabled={update.isPending}
            >
              Cancelar
            </Button>
            <Button type="submit" loading={update.isPending}>
              Guardar
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}

/**
 * Links of the members' area to Google Drive folders or files (D-068: the minutes and accounts stay in Drive). The address is a
 * capability ("anyone with the link"): the API only returns it to members and to the board.
 */
export function DriveLinksCard() {
  const links = useMemberLinks();
  const create = useCreateLink();
  const remove = useDeleteLink();
  const [editing, setEditing] = useState<MemberLink | null>(null);
  const [deleting, setDeleting] = useState<MemberLink | null>(null);
  const form = useForm<LinkForm>({
    resolver: zodResolver(linkSchema),
    defaultValues: EMPTY,
  });

  return (
    <Card withBorder>
      <Stack>
        <Title order={4}>Carpetas de Google Drive</Title>
        <Text size="sm" c="dimmed">
          Enlaces a carpetas o archivos de Drive (por ejemplo, las actas y las
          cuentas). Solo los verán las personas socias con sesión iniciada; en
          Drive, la carpeta debe estar compartida como «Cualquier persona con el
          enlace».
        </Text>
        <form
          noValidate
          onSubmit={(e) =>
            void form.handleSubmit((values) => {
              create.mutate(values, {
                onSuccess: () => {
                  notifications.show({
                    color: "green",
                    message: "Enlace añadido.",
                  });
                  form.reset({ ...EMPTY, category: values.category });
                },
              });
            })(e)
          }
        >
          <Stack>
            <LinkFields form={form} />
            {create.isError ? (
              <Alert color="red" role="alert">
                {errorMessage(create.error)}
              </Alert>
            ) : null}
            <Group>
              <Button type="submit" loading={create.isPending}>
                Añadir enlace
              </Button>
            </Group>
          </Stack>
        </form>

        {links.isPending ? (
          <Loading />
        ) : links.isError ? (
          <ErrorNotice
            error={links.error}
            onRetry={() => void links.refetch()}
          />
        ) : links.data.items.length === 0 ? (
          <Text c="dimmed">Todavía no hay enlaces.</Text>
        ) : (
          <Table.ScrollContainer minWidth={640}>
            <Table striped>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Título</Table.Th>
                  <Table.Th>Categoría</Table.Th>
                  <Table.Th>Enlace</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {links.data.items.map((item) => (
                  <Table.Tr key={item.id}>
                    <Table.Td>{item.title}</Table.Td>
                    <Table.Td>
                      <Badge variant="light">
                        {categoryLabel(item.category)}
                      </Badge>
                    </Table.Td>
                    <Table.Td>
                      <Anchor
                        href={item.url}
                        target="_blank"
                        rel="noopener noreferrer"
                      >
                        Abrir en Drive
                      </Anchor>
                    </Table.Td>
                    <Table.Td>
                      <Group gap="xs" wrap="nowrap" justify="flex-end">
                        <Button
                          size="compact-sm"
                          variant="default"
                          onClick={() => setEditing(item)}
                        >
                          Editar
                        </Button>
                        <Button
                          size="compact-sm"
                          variant="light"
                          color="red"
                          onClick={() => setDeleting(item)}
                        >
                          Eliminar
                        </Button>
                      </Group>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Stack>

      <EditLinkModal link={editing} onClose={() => setEditing(null)} />
      <ConfirmDialog
        opened={deleting !== null}
        title="Eliminar enlace"
        message={`Se quitará "${deleting?.title ?? ""}" del área de socios. La carpeta de Drive no se borra.`}
        confirmLabel="Eliminar"
        danger
        loading={remove.isPending}
        onClose={() => setDeleting(null)}
        onConfirm={() => {
          if (!deleting) return;
          remove.mutate(deleting.id, {
            onSuccess: () => {
              notifications.show({
                color: "green",
                message: "Enlace eliminado.",
              });
              setDeleting(null);
            },
            onError: (error) => {
              notifications.show({
                color: "red",
                message: errorMessage(error),
              });
              setDeleting(null);
            },
          });
        }}
      />
    </Card>
  );
}
