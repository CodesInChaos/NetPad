import {ScriptOutput, ScriptOutputPart, Settings} from "@application/api";
import {DumpContainer} from "../../../../../../src/windows/main/panes/output-pane/components/dump-container";

describe("DumpContainer", () => {
    let container: DumpContainer;

    const show = (body: string, elapsedMs: number) => {
        container.appendOutput(new ScriptOutput({kind: "Result", order: 0, body, format: "Html", elapsedMs}));
        jest.runAllTimers();
    };

    beforeEach(() => {
        jest.useFakeTimers();
        container = new DumpContainer(new Settings());
    });

    afterEach(() => {
        container.dispose();
        jest.useRealTimers();
    });

    test("stamps a dump's timing on its type line, after the type", () => {
        show(`<div class="group"><table><thead><tr class="table-info-header"><th>Car[]</th></tr></thead><tbody></tbody></table></div>`, 12);

        const row = container.element.querySelector(".table-info-header > th > .dump-type-line")!;
        expect(Array.from(row.children, child => child.className)).toEqual(["dump-type", "dump-elapsed"]);
        expect(row.querySelector(".dump-elapsed")!.textContent).toBe("at 12 ms");
    });

    test("takes output that is followed while it is not on the page", () => {
        // The output of a script is only on the page while that script is the one that is shown
        expect(container.element.parentElement).toBeNull();
        container.scrollOnOutput = true;

        show(`<div class="group text">Hello</div>`, 1);
        show(`<div class="group text"> world</div>`, 2);
        show(`<div class="group"><table><tbody></tbody></table></div>`, 3);

        expect(Array.from(container.element.children, child => child.textContent)).toEqual(["Hello world", ""]);
    });

    test("caps the width of long text in every body of a table", () => {
        const longText = "x".repeat(300);
        show(`<div class="group"><table><tbody><tr><td>short</td></tr></tbody><tbody><tr><td>${longText}</td></tr></tbody></table></div>`, 1);

        const cells = Array.from(container.element.querySelectorAll<HTMLElement>("td"), td => td.style.maxWidth);
        expect(cells).toEqual(["", "30vw"]);
    });

    test("does not stamp output without a type line", () => {
        show(`<div class="group text">Hello</div>`, 12);

        expect(container.element.querySelector(".dump-elapsed")).toBeNull();
    });

    describe("a dump that arrives in parts", () => {
        const row = (...values: (number | string)[]) => "<tr>"
            + values.map(v => `<td class="property-value${typeof v === "number" ? " numeric" : ""}">${v}</td>`).join("")
            + "</tr>";

        const firstPartBody = (rows: string, itemCount: string) => `<div class="group"><table data-dump-id="dump1"><thead>`
            + `<tr class="table-info-header"><th colspan="2">IEnumerable&lt;Car&gt;<span class="item-count">${itemCount}</span></th></tr>`
            + `<tr class="table-data-header"><th>Id</th><th>Seats</th></tr>`
            + `</thead><tbody>${rows}</tbody></table></div>`;

        const showPart = (index: number, body: string, itemCount: string, isLast = false, order = 1, into = container) => {
            into.appendOutput(new ScriptOutput({
                kind: "Result",
                order,
                body,
                format: "Html",
                part: new ScriptOutputPart({id: "dump1", index, isLast, itemCountHtml: itemCount}),
            }));
            jest.runAllTimers();
        };

        // The first part: a table with the row (1, 4).
        const showFirstPart = (order = 1) => showPart(0, firstPartBody(row(1, 4), "1 items"), "1 items", false, order);

        const table = () => container.element.querySelector<HTMLTableElement>(".group > table")!;
        const cells = () => Array.from(table().tBodies[0].rows, r => Array.from(r.cells, c => c.textContent));

        test("adds the rows of later parts to the table of the first part", () => {
            showFirstPart();
            showPart(1, row(2, 2) + row(3, 5), "3 items");
            showPart(2, row(4, 7), "4 items", true);

            expect(container.element.querySelectorAll("table")).toHaveLength(1);
            expect(cells()).toEqual([["1", "4"], ["2", "2"], ["3", "5"], ["4", "7"]]);
        });

        test("shows the item count of the latest part", () => {
            showFirstPart();
            showPart(1, row(2, 2), "2 items");

            expect(table().querySelector(".item-count")!.textContent).toBe("2 items");

            showPart(2, "", "First&nbsp;2&nbsp;items", true);

            expect(table().querySelector(".item-count")!.textContent).toBe("First\u00a02\u00a0items");
        });

        test("marks the table as in progress until the last part arrives", () => {
            showFirstPart();
            expect(table().hasAttribute("data-dump-id")).toBe(true);

            showPart(1, row(2, 2), "2 items");
            expect(table().hasAttribute("data-dump-id")).toBe(true);

            showPart(2, "", "2 items", true);
            expect(table().hasAttribute("data-dump-id")).toBe(false);
        });

        test("keeps the parts that arrive before the first part is rendered", () => {
            // The dump has order 2, so its first part waits for the output with order 1.
            showFirstPart(2);
            showPart(1, row(2, 2), "2 items", true, 2);

            expect(container.element.querySelector("table")).toBeNull();

            container.appendOutput(new ScriptOutput({kind: "Result", order: 1, body: `<div class="group text">Hello<br/></div>`, format: "Html"}));
            jest.runAllTimers();

            expect(cells()).toEqual([["1", "4"], ["2", "2"]]);
            expect(table().querySelector(".item-count")!.textContent).toBe("2 items");
            expect(table().hasAttribute("data-dump-id")).toBe(false);
        });

        test("stops aligning a column as numeric when a later part holds a value in it that is not a number", () => {
            showFirstPart();

            const numericColumns = () => Array.from(
                table().querySelectorAll(":scope > thead > .table-data-header > th"),
                th => th.classList.contains("numeric-column"));

            expect(numericColumns()).toEqual([true, true]);

            showPart(1, row(2, "many"), "2 items", true);

            expect(numericColumns()).toEqual([true, false]);
            expect(Array.from(table().tBodies[0].rows, r => r.cells[1].classList.contains("numeric-column")))
                .toEqual([false, false]);
        });

        test("aligns the cells of later parts in a column that stays numeric", () => {
            showFirstPart();
            showPart(1, row(2, 2), "2 items");
            showPart(2, row(3, 5), "3 items", true);

            expect(Array.from(table().tBodies[0].rows, r => Array.from(r.cells, c => c.classList.contains("numeric-column"))))
                .toEqual([[true, true], [true, true], [true, true]]);
        });

        test("aligns a column as numeric once a later part holds its first value", () => {
            const nullCell = `<td class="property-value"><span class="null">null</span></td>`;
            showPart(0, firstPartBody(`<tr><td class="property-value numeric">1</td>${nullCell}</tr>`, "1 items"), "1 items");
            showPart(1, row(2, 2), "2 items", true);

            expect(Array.from(table().tBodies[0].rows, r => r.cells[1].classList.contains("numeric-column")))
                .toEqual([true, true]);
        });

        test("makes the tables inside the rows of a later part collapsible", () => {
            showFirstPart();
            showPart(1, `<tr><td>2</td><td><table><thead><tr class="table-info-header"><th>Int32[]</th></tr></thead>`
                + `<tbody><tr><td>1</td></tr></tbody></table></td></tr>`, "2 items", true);

            const nested = table().querySelector<HTMLTableElement>("tbody table")!;
            nested.querySelector<HTMLElement>(".table-info-header > th")!.click();

            expect(nested.classList.contains("collapsed")).toBe(true);
        });

        test("stops marking the table as in progress when the run ends, and still takes parts that arrive late", () => {
            showFirstPart();

            container.endDumpsInParts();
            expect(table().hasAttribute("data-dump-id")).toBe(false);

            showPart(1, row(2, 2), "2 items", true);
            expect(cells()).toEqual([["1", "4"], ["2", "2"]]);
        });

        test("does not mark the table as in progress when its first part arrives after the run ended", () => {
            container.endDumpsInParts();
            showFirstPart();

            expect(table().hasAttribute("data-dump-id")).toBe(false);

            showPart(1, row(2, 2), "2 items", true);
            expect(cells()).toEqual([["1", "4"], ["2", "2"]]);
        });

        test("marks the table as in progress again in the next run", () => {
            container.endDumpsInParts();
            container.clearOutput(true);
            showFirstPart();

            expect(table().hasAttribute("data-dump-id")).toBe(true);
        });

        describe("that removes itself after a while", () => {
            const showFirstPartThatRemovesItself = () => {
                const body = firstPartBody(row(1, 4), "1 items").replace(`class="group"`, `class="group" data-destruct="2000"`);
                container.appendOutput(new ScriptOutput({
                    kind: "Result", order: 1, body, format: "Html",
                    part: new ScriptOutputPart({id: "dump1", index: 0, isLast: false, itemCountHtml: "1 items"}),
                }));
                jest.advanceTimersByTime(100);
            };

            const addLastPart = () => {
                container.appendOutput(new ScriptOutput({
                    kind: "Result", order: 1, body: row(2, 2), format: "Html",
                    part: new ScriptOutputPart({id: "dump1", index: 1, isLast: true, itemCountHtml: "2 items"}),
                }));
            };

            test("stays while its parts are still arriving", () => {
                showFirstPartThatRemovesItself();

                jest.advanceTimersByTime(10000);

                expect(table()).not.toBeNull();
            });

            test("is removed that while after its last part arrived", () => {
                showFirstPartThatRemovesItself();
                jest.advanceTimersByTime(10000);
                addLastPart();

                jest.advanceTimersByTime(1900);
                expect(cells()).toEqual([["1", "4"], ["2", "2"]]);

                jest.advanceTimersByTime(200);
                expect(container.element.querySelector("table")).toBeNull();
            });

            test("is removed that while after the run ended, if its last part never arrived", () => {
                showFirstPartThatRemovesItself();
                container.endDumpsInParts();

                jest.advanceTimersByTime(1900);
                expect(table()).not.toBeNull();

                jest.advanceTimersByTime(200);
                expect(container.element.querySelector("table")).toBeNull();
            });
        });

        test("takes the parts of a dump that was shown from saved HTML", () => {
            showFirstPart();

            const other = new DumpContainer(new Settings());
            other.setHtml(container.getHtml());
            showPart(1, row(2, 2), "2 items", true, 1, other);

            expect(other.element.querySelectorAll(".group > table > tbody > tr")).toHaveLength(2);
            other.dispose();
        });
    });
});
