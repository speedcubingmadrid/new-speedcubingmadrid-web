import { describe, expect, it } from "vitest";
import { moved, photosText } from "./galleries";

describe("galleries", () => {
  it("moves a photo one place and ignores moves past the ends", () => {
    expect(moved(["a", "b", "c"], 1, -1)).toEqual(["b", "a", "c"]);
    expect(moved(["a", "b", "c"], 1, 1)).toEqual(["a", "c", "b"]);
    expect(moved(["a", "b", "c"], 0, -1)).toEqual(["a", "b", "c"]);
    expect(moved(["a", "b", "c"], 2, 1)).toEqual(["a", "b", "c"]);
  });

  it("counts photos", () => {
    expect(photosText(1, 0)).toBe("1 foto");
    expect(photosText(12, 2)).toBe("12 fotos (2 ocultas)");
    expect(photosText(3, 1)).toBe("3 fotos (1 oculta)");
  });
});
