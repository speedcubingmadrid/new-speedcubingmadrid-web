import { useState } from "react";
import { Alert, Button, Group, NumberInput, SimpleGrid, Stack, TagsInput, Text, TextInput } from "@mantine/core";
import type { SeasonBody } from "../../api/league";
import { errorMessage } from "../../lib/errors";
import { maxPointsRange } from "../../lib/league";

const STANDARD = ["333", "222", "444", "555", "666", "777", "333fm", "333oh", "333bf", "333mbf", "444bf", "555bf", "clock", "sq1", "minx", "pyram", "skewb"];
const FAMILY = ["333", "222", "pyram"];

export function emptySeason(): SeasonBody {
  const year = new Date().getFullYear() + 1;
  return {
    code: String(year),
    name: `Liga AMS ${year}`,
    startsOn: `${year}-01-01`,
    endsOn: `${year}-12-31`,
    maxPerDivision: 10,
    maxPoints: 6,
    familyMaxPoints: 5,
    events: STANDARD,
    familyEvents: FAMILY,
  };
}

/** Create or edit a season (only while it has not started). The API validates everything again. */
export function SeasonForm({
  initial,
  submitLabel,
  loading,
  error,
  onSubmit,
}: {
  initial: SeasonBody;
  submitLabel: string;
  loading: boolean;
  error: unknown;
  onSubmit: (body: SeasonBody) => void;
}) {
  const [value, setValue] = useState<SeasonBody>(initial);
  const set = <K extends keyof SeasonBody>(key: K, v: SeasonBody[K]) => setValue((s) => ({ ...s, [key]: v }));
  const range = maxPointsRange(value.maxPerDivision);

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        onSubmit(value);
      }}
    >
      <Stack>
        <SimpleGrid cols={{ base: 1, sm: 2 }}>
          <TextInput label="Código (en la dirección web)" required value={value.code} onChange={(e) => set("code", e.currentTarget.value)} />
          <TextInput label="Nombre" required value={value.name} onChange={(e) => set("name", e.currentTarget.value)} />
          <TextInput label="Empieza" type="date" required value={value.startsOn} onChange={(e) => set("startsOn", e.currentTarget.value)} />
          <TextInput label="Termina" type="date" required value={value.endsOn} onChange={(e) => set("endsOn", e.currentTarget.value)} />
          <NumberInput label="Máximo por división (N)" min={2} required value={value.maxPerDivision} onChange={(v) => set("maxPerDivision", Number(v) || 0)} />
          <NumberInput
            label="Puntos máximos (X)"
            description={`Entre ${range.min} y ${range.max}. También es el mínimo de personas por división.`}
            required
            value={value.maxPoints}
            onChange={(v) => set("maxPoints", Number(v) || 0)}
          />
          <NumberInput label="Puntos máximos de Familiares" min={1} required value={value.familyMaxPoints} onChange={(v) => set("familyMaxPoints", Number(v) || 0)} />
        </SimpleGrid>
        <TagsInput label="Categorías de la Liga (eventos WCA)" value={value.events ?? []} onChange={(v) => set("events", v)} />
        <TagsInput label="Categorías de Familiares" value={value.familyEvents ?? []} onChange={(v) => set("familyEvents", v)} />
        <Text size="xs" c="dimmed">
          Identificadores de la WCA: 333, 222, 444, 555, 666, 777, 333fm, 333oh, 333bf, 333mbf, 444bf, 555bf, clock, sq1, minx, pyram,
          skewb, fto.
        </Text>
        {error ? <Alert color="red">{errorMessage(error)}</Alert> : null}
        <Group justify="end">
          <Button type="submit" loading={loading}>
            {submitLabel}
          </Button>
        </Group>
      </Stack>
    </form>
  );
}
