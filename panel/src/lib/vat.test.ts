import { describe, expect, it } from "vitest";
import { defaultPeriod, percent, periodLabel, reportYears, rowTypeLabel, sourceLabel } from "./vat";

describe("vat report helpers", () => {
  it("offers the current year and the five before it", () => {
    expect(reportYears(new Date(2027, 4, 10))).toEqual([2027, 2026, 2025, 2024, 2023, 2022]);
  });

  it("defaults to the quarter that has just ended", () => {
    expect(defaultPeriod(new Date(2027, 1, 15))).toEqual({ year: 2026, quarter: 4 });
    expect(defaultPeriod(new Date(2027, 3, 1))).toEqual({ year: 2027, quarter: 1 });
    expect(defaultPeriod(new Date(2027, 11, 31))).toEqual({ year: 2027, quarter: 3 });
  });

  it("labels periods, rows, sources and rates", () => {
    expect(periodLabel("2T")).toBe("2.º trimestre");
    expect(periodLabel("total")).toBe("Total");
    expect(rowTypeLabel("refund")).toBe("Reembolso");
    expect(rowTypeLabel("charge")).toBe("Cobro");
    expect(sourceLabel("stripe", null)).toBe("Stripe");
    expect(sourceLabel("manual", "bizum")).toBe("Manual (bizum)");
    expect(percent(21)).toBe("21 %");
    expect(percent(0)).toBe("0 %");
  });
});
