import { describe, expect, it } from "vitest";
import {
  buildUploadForm,
  categoryLabel,
  documentSchema,
  fileProblem,
  formatSize,
  isDriveUrl,
  linkSchema,
} from "./documents";

describe("documents helpers", () => {
  it("formats sizes in Spanish units", () => {
    expect(formatSize(850)).toBe("850 B");
    expect(formatSize(1536)).toBe("1,5 KB");
    expect(formatSize(3 * 1024 * 1024)).toBe("3 MB");
    expect(formatSize(-1)).toBe("—");
  });

  it("labels categories and leaves unknown ones as they are", () => {
    expect(categoryLabel("actas")).toBe("Actas");
    expect(categoryLabel("cuentas")).toBe("Cuentas");
    expect(categoryLabel("otro-raro")).toBe("otro-raro");
  });

  it("flags files that cannot be uploaded", () => {
    expect(fileProblem({ name: "acta.pdf", size: 1000 })).toBeNull();
    expect(fileProblem({ name: "FOTO.JPG", size: 1000 })).toBeNull();
    expect(fileProblem({ name: "acta.pdf", size: 0 })).toMatch(/vacío/);
    expect(fileProblem({ name: "acta.pdf", size: 21 * 1024 * 1024 })).toMatch(
      /máximo/,
    );
    expect(fileProblem({ name: "virus.exe", size: 10 })).toMatch(
      /Solo se admiten/,
    );
    expect(fileProblem({ name: "sinextension", size: 10 })).toMatch(
      /Solo se admiten/,
    );
    expect(fileProblem({ name: "x.pdf", size: 600 }, 500)).toMatch(/máximo/);
  });

  it("validates the form fields", () => {
    expect(
      documentSchema.safeParse({
        title: "Acta 2026",
        category: "actas",
        date: "2026-05-20",
      }).success,
    ).toBe(true);
    expect(
      documentSchema.safeParse({
        title: "ab",
        category: "actas",
        date: "2026-05-20",
      }).success,
    ).toBe(false);
    expect(
      documentSchema.safeParse({
        title: "Acta 2026",
        category: "secretos",
        date: "2026-05-20",
      }).success,
    ).toBe(false);
    expect(
      documentSchema.safeParse({
        title: "Acta 2026",
        category: "actas",
        date: "20/05/2026",
      }).success,
    ).toBe(false);
  });

  it("builds the multipart body with the fields before the file", () => {
    const file = new File(["%PDF-1.4"], "acta.pdf", {
      type: "application/pdf",
    });
    const form = buildUploadForm(
      { title: "  Acta 2026 ", category: "actas", date: "2026-05-20" },
      file,
    );
    expect([...form.keys()]).toEqual(["title", "category", "date", "file"]);
    expect(form.get("title")).toBe("Acta 2026");
    expect((form.get("file") as File).name).toBe("acta.pdf");
  });
});

describe("Google Drive links", () => {
  it.each([
    "https://drive.google.com/drive/folders/abc?usp=sharing",
    "https://docs.google.com/spreadsheets/d/abc/edit",
    "  https://DRIVE.google.com/file/d/abc/view  ",
  ])("accepts %s", (url) => {
    expect(isDriveUrl(url)).toBe(true);
  });

  it.each([
    "http://drive.google.com/drive/folders/abc",
    "https://drive.google.com.evil.example/x",
    "https://user:pass@drive.google.com/x",
    "https://drive.google.com:8443/x",
    "javascript:alert(1)",
    "/area-socios",
    "",
  ])("rejects %s", (url) => {
    expect(isDriveUrl(url)).toBe(false);
  });

  it("validates the link form", () => {
    expect(
      linkSchema.safeParse({
        title: "Actas",
        category: "actas",
        url: "https://drive.google.com/drive/folders/abc",
      }).success,
    ).toBe(true);
    expect(
      linkSchema.safeParse({
        title: "Actas",
        category: "actas",
        url: "https://example.com/x",
      }).success,
    ).toBe(false);
  });
});
