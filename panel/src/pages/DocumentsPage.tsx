import { useState } from "react";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import {
  Alert,
  Badge,
  Button,
  Card,
  FileInput,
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
  useDeleteDocument,
  useMemberDocuments,
  useUpdateDocument,
  useUploadDocument,
} from "../api/client";
import type { MemberDocument } from "../api/types";
import { ErrorNotice, Loading } from "../components/common";
import { DriveLinksCard } from "./DriveLinksCard";
import { ConfirmDialog } from "../components/dialogs";
import {
  buildUploadForm,
  CATEGORY_OPTIONS,
  categoryLabel,
  DEFAULT_MAX_BYTES,
  documentSchema,
  FILE_ACCEPT,
  fileProblem,
  formatSize,
  type DocumentForm,
} from "../lib/documents";
import { errorMessage } from "../lib/errors";
import { formatDate, formatDateTime } from "../lib/format";

function today(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

function UploadCard({ maxBytes }: { maxBytes: number }) {
  const upload = useUploadDocument();
  const [file, setFile] = useState<File | null>(null);
  const [fileError, setFileError] = useState<string | null>(null);
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<DocumentForm>({
    resolver: zodResolver(documentSchema),
    defaultValues: { title: "", category: "actas", date: today() },
  });

  const choose = (picked: File | null) => {
    setFile(picked);
    setFileError(picked ? fileProblem(picked, maxBytes) : null);
  };

  return (
    <Card withBorder>
      <form
        noValidate
        onSubmit={(e) =>
          void handleSubmit((values) => {
            if (!file) {
              setFileError("Elige un archivo.");
              return;
            }
            const problem = fileProblem(file, maxBytes);
            if (problem) {
              setFileError(problem);
              return;
            }
            upload.mutate(buildUploadForm(values, file), {
              onSuccess: () => {
                notifications.show({
                  color: "green",
                  message: "Documento subido.",
                });
                reset({ title: "", category: values.category, date: today() });
                setFile(null);
                setFileError(null);
              },
            });
          })(e)
        }
      >
        <Stack>
          <Title order={4}>Subir un documento</Title>
          <Text size="sm" c="dimmed">
            Solo lo verán las personas socias con sesión iniciada. PDF, Word,
            Excel, OpenDocument, PNG o JPG, hasta {formatSize(maxBytes)}.
          </Text>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput
              label="Título"
              error={errors.title?.message}
              {...register("title")}
            />
            <NativeSelect
              label="Categoría"
              data={CATEGORY_OPTIONS}
              error={errors.category?.message}
              {...register("category")}
            />
            <TextInput
              label="Fecha del documento"
              type="date"
              error={errors.date?.message}
              {...register("date")}
            />
          </SimpleGrid>
          <FileInput
            label="Archivo"
            placeholder="Elige un archivo"
            accept={FILE_ACCEPT}
            clearable
            value={file}
            onChange={choose}
            error={fileError}
          />
          {upload.isError ? (
            <Alert color="red" role="alert">
              {errorMessage(upload.error)}
            </Alert>
          ) : null}
          <Group>
            <Button type="submit" loading={upload.isPending}>
              Subir documento
            </Button>
          </Group>
        </Stack>
      </form>
    </Card>
  );
}

function EditModal({
  document,
  onClose,
}: {
  document: MemberDocument | null;
  onClose: () => void;
}) {
  const update = useUpdateDocument();
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<DocumentForm>({
    resolver: zodResolver(documentSchema),
    values: document
      ? {
          title: document.title,
          category: document.category,
          date: document.date,
        }
      : { title: "", category: "actas", date: today() },
  });

  return (
    <Modal
      opened={document !== null}
      onClose={onClose}
      title="Editar documento"
      centered
    >
      <form
        noValidate
        onSubmit={(e) =>
          void handleSubmit((values) => {
            if (!document) return;
            update.mutate(
              { id: document.id, values },
              {
                onSuccess: () => {
                  notifications.show({
                    color: "green",
                    message: "Documento actualizado.",
                  });
                  onClose();
                },
              },
            );
          })(e)
        }
      >
        <Stack>
          <TextInput
            label="Título"
            data-autofocus
            error={errors.title?.message}
            {...register("title")}
          />
          <NativeSelect
            label="Categoría"
            data={CATEGORY_OPTIONS}
            error={errors.category?.message}
            {...register("category")}
          />
          <TextInput
            label="Fecha del documento"
            type="date"
            error={errors.date?.message}
            {...register("date")}
          />
          <Text size="sm" c="dimmed">
            El archivo no se puede cambiar: borra el documento y sube otro.
          </Text>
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

/** Board screen: members-only Google Drive links (D-068) and documents (accounts, assembly minutes, ...): list, upload, edit and delete. */
export function DocumentsPage() {
  const documents = useMemberDocuments();
  const remove = useDeleteDocument();
  const [editing, setEditing] = useState<MemberDocument | null>(null);
  const [deleting, setDeleting] = useState<MemberDocument | null>(null);

  if (documents.isPending) return <Loading />;
  if (documents.isError)
    return (
      <ErrorNotice
        error={documents.error}
        onRetry={() => void documents.refetch()}
      />
    );
  const { items, maxBytes } = documents.data;

  return (
    <Stack gap="lg">
      <Title order={2}>Documentos de socios</Title>
      <DriveLinksCard />
      <UploadCard maxBytes={maxBytes || DEFAULT_MAX_BYTES} />

      <Card withBorder>
        <Title order={4} mb="sm">
          Documentos publicados
        </Title>
        {items.length === 0 ? (
          <Text c="dimmed">Todavía no hay documentos.</Text>
        ) : (
          <Table.ScrollContainer minWidth={760}>
            <Table striped>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Título</Table.Th>
                  <Table.Th>Categoría</Table.Th>
                  <Table.Th>Fecha</Table.Th>
                  <Table.Th>Archivo</Table.Th>
                  <Table.Th>Subido</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {items.map((item) => (
                  <Table.Tr key={item.id}>
                    <Table.Td>{item.title}</Table.Td>
                    <Table.Td>
                      <Badge variant="light">
                        {categoryLabel(item.category)}
                      </Badge>
                    </Table.Td>
                    <Table.Td>{formatDate(item.date)}</Table.Td>
                    <Table.Td>
                      {item.fileName} ({formatSize(item.size)})
                    </Table.Td>
                    <Table.Td>
                      {formatDateTime(item.uploadedAt)}
                      {item.uploadedBy ? ` · ${item.uploadedBy}` : ""}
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
      </Card>

      <EditModal document={editing} onClose={() => setEditing(null)} />
      <ConfirmDialog
        opened={deleting !== null}
        title="Eliminar documento"
        message={`Se borrará "${deleting?.title ?? ""}" y las personas socias dejarán de verlo. Esta acción no se puede deshacer.`}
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
                message: "Documento eliminado.",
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
    </Stack>
  );
}
