import {WithDisposables} from "@common";
import {ResizableTable} from "@application/tables/resizable-table";
import {IconName, createIconElement} from "@application/ui/np-icon/icons";

export class ResultControls extends WithDisposables {
    /**
     * Marks the table of a dump that is still arriving in parts, and holds the id of the dump. The first
     * part of such a dump arrives with it.
     */
    public static readonly dumpIdAttribute = "data-dump-id";

    // What is known about the columns of tables that gained rows after they were bound, so that only
    // the new rows have to be read. See classifyValues().
    private numericColumns = new WeakMap<HTMLTableElement, Map<number, boolean>>();

    constructor(private readonly resultsElement: HTMLElement) {
        super();
    }

    public bind(content: DocumentFragment) {

        for (const titledGroup of Array.from(content.querySelectorAll(".group.titled"))) {
            const title = titledGroup.querySelector(".title");
            if (!title) continue;

            const table = ResultControls.titledTable(titledGroup);

            const clickHandler = (e: Event) => {
                const selection = document.getSelection();
                if (selection && selection.toString() && (e.target as Element).contains(selection.anchorNode)) return;

                if (table) this.toggle(table);
                else if (titledGroup.classList.contains("collapsed")) titledGroup.classList.remove("collapsed");
                else titledGroup.classList.add("collapsed");
            };

            title.addEventListener("click", clickHandler);
            this.addDisposable(() => title.removeEventListener("click", clickHandler));
        }

        for (const table of Array.from(content.querySelectorAll("table"))) {

            table.classList.add("table", "table-sm", "table-bordered");

            table.parentElement?.classList.add("has-table");

            // Collapse/Expand functionality
            const collapseTarget = this.getTableCollapseTarget(table);
            if (collapseTarget) {
                collapseTarget.classList.add("collapse-actionable");
                const clickHandler = (e: Event) => {
                    const selection = document.getSelection();
                    if (selection && selection.toString() && (e.target as Element).contains(selection.anchorNode)) return;

                    if ((e.target as Element).closest("a")) return;

                    this.toggle(table);
                };
                collapseTarget.addEventListener("click", clickHandler);

                this.addDisposable(() => {
                    collapseTarget?.removeEventListener("click", clickHandler);
                });

                this.placeCaret(table);
            }

            const resizableTable = new ResizableTable(table, collapseTarget);
            resizableTable.init();
            this.addDisposable(resizableTable);

            this.classifyValues(table);
        }

        for (const group of Array.from(content.querySelectorAll(".group[data-destruct]:not([data-destruct=''])"))) {
            // A dump that is still arriving in parts is removed only after it has ended.
            if (group.querySelector(`:scope > table[${ResultControls.dumpIdAttribute}]`)) {
                continue;
            }

            this.removeWhenDue(group);
        }
    }

    /**
     * Removes a group once the time its `data-destruct` attribute gives has passed, counted from now.
     * Does nothing if the group has no such attribute.
     */
    public removeWhenDue(group: Element) {
        const val = group.getAttribute("data-destruct");
        if (!val) {
            return;
        }

        const milliseconds = Number(val);
        if (isNaN(milliseconds)) {
            return;
        }

        setTimeout(() => group.remove(), milliseconds);
    }

    /**
     * Brings a table up to date after rows were added to it. The rows must already be bound.
     */
    public rowsAdded(table: HTMLTableElement, rows: Element[]) {
        const numericColumns = this.numericColumns.get(table);

        // The first time, the whole table is read to learn its columns. After that only the new rows are.
        this.numericColumns.set(table, numericColumns
            ? this.classifyValues(table, rows, numericColumns)
            : this.classifyValues(table));
    }

    /**
     * Decides which columns of a table hold nothing but numbers, and marks every cell in them so
     * they can align right.
     * @param table The table to classify.
     * @param rows The rows to read. All rows of the table, unless given.
     * @param numericColumns What was learned from the rows that were read before, by column index:
     * whether every value in the column is a number. A column that held no value yet is not in it.
     * @returns The numeric columns, brought up to date with the rows read.
     */
    private classifyValues(
        table: HTMLTableElement,
        rows?: Element[],
        numericColumns = new Map<number, boolean>()
    ): Map<number, boolean> {
        if (table.tBodies.length === 0) return numericColumns;

        // The rows of every body of this table; a table of raw HTML can have more than one.
        const allRows = () => Array.from(table.rows).filter(row => row.parentElement?.tagName === "TBODY") as Element[];
        rows ??= allRows();

        const header = table.querySelector(":scope > thead > tr.table-data-header");
        const isCollection = !!header;
        if (isCollection) {
            table.classList.add("columnar");
        }

        // A column is numeric only if every value in it is.
        for (const row of rows) {
            const cells = Array.from(row.children) as HTMLTableCellElement[];

            for (let index = 0; index < cells.length; index++) {
                const cell = cells[index];
                if (cell.tagName !== "TD") continue;

                // If cell only contains text, and that text is relatively long
                if (cell.childElementCount === 0 && cell.innerHTML.length > 200) {
                    cell.style.maxWidth = "30vw";
                }

                // Null and empty cells don't count, or a single null would make an `int?` column non-numeric.
                if (!isCollection || ResultControls.containsNullOrIsEmpty(cell)) continue;

                const stillNumeric = numericColumns.get(index) ?? true;
                numericColumns.set(index, stillNumeric && cell.classList.contains("numeric"));
            }
        }

        if (!isCollection) return numericColumns;

        for (const [index, numeric] of numericColumns) {
            const headerCell = header.children[index];
            const wasNumeric = headerCell?.classList.contains("numeric-column") ?? false;
            if (!wasNumeric && !numeric) continue;

            // A column that stays numeric only needs its new cells marked.
            for (const row of wasNumeric === numeric ? rows : allRows()) {
                row.children[index]?.classList.toggle("numeric-column", numeric);
            }

            headerCell?.classList.toggle("numeric-column", numeric);
        }

        return numericColumns;
    }

    private static containsNullOrIsEmpty(cell: HTMLTableCellElement): boolean {
        if (cell.childElementCount === 0) {
            return !cell.textContent?.trim();
        }

        return cell.children.length === 1 && cell.children[0].classList.contains("null");
    }

    public expand(table: HTMLTableElement) {
        table.classList.remove("collapsed");
        this.placeCaret(table);
    }

    public collapse(table: HTMLTableElement) {
        table.classList.add("collapsed");
        this.placeCaret(table);
    }

    public toggle(table: HTMLTableElement) {
        if (table.classList.contains("collapsed"))
            this.expand(table);
        else
            this.collapse(table);
    }

    private placeCaret(table: HTMLTableElement) {
        const typeLine = ResultControls.typeLine(table);
        const titledGroup = table.parentElement?.closest(".group.titled");
        const host = titledGroup && ResultControls.titledTable(titledGroup) === table
            ? titledGroup.querySelector(":scope > .title")
            : typeLine?.type ?? this.getTableCollapseTarget(table);
        if (!host) return;

        const icon: IconName = table.classList.contains("collapsed") ? "chevron-right" : "chevron-down";
        const caret = createIconElement(icon);
        if (!caret) return;

        caret.classList.add("dump-caret");

        const existing = host.querySelector(":scope > .dump-caret");
        if (existing) existing.replaceWith(caret);
        else host.prepend(caret);
    }

    /**
     * Returns a table's type-line row and the group in it that holds the caret, the type and the
     * item count, building them on first use.
     */
    public static typeLine(table: HTMLTableElement): { row: Element, type: Element } | null {
        const cell = table.querySelector(":scope > thead > tr.table-info-header > th");
        if (!cell) return null;

        const existing = cell.querySelector(":scope > .dump-type-line");
        if (existing) return {row: existing, type: existing.querySelector(":scope > .dump-type")!};

        const row = document.createElement("div");
        row.className = "dump-type-line";
        const type = document.createElement("span");
        type.className = "dump-type";

        const stamps = Array.from(cell.querySelectorAll(":scope > .dump-elapsed"));
        type.append(...Array.from(cell.childNodes).filter(node => !stamps.includes(node as Element)));
        row.append(type, ...stamps);
        cell.append(row);

        return {row, type};
    }

    private static titledTable(titledGroup: Element): HTMLTableElement | null {
        return titledGroup.querySelector(":scope > table");
    }

    private getTableCollapseTarget(table: HTMLTableElement): Element | null {
        let collapseTarget = table.querySelector(":scope > thead > tr.table-info-header > th");
        if (!collapseTarget)
            collapseTarget = table.querySelector(":scope > thead > tr > th");

        return collapseTarget;
    }

    public expandAll(level?: number) {
        if (!level) {
            this.querySelectorAll("table").forEach(t => this.expand(t as HTMLTableElement));
            this.querySelectorAll(".group.titled").forEach(t => t.classList.remove("collapsed"));
            return;
        }

        this.querySelectorAll("table")
            .filter(table => ResultControls.levelOf(table, this.resultsElement) <= level)
            .forEach(table => this.expand(table as HTMLTableElement));
    }

    public collapseAll(level?: number, root?: Element | DocumentFragment) {
        if (!root) root = this.resultsElement;

        if (!level) {
            root.querySelectorAll("table").forEach(t => this.collapse(t as HTMLTableElement));
            root.querySelectorAll(".group.titled").forEach(t => {
                if (!ResultControls.titledTable(t)) t.classList.add("collapsed");
            });
            return;
        }

        Array.from(root.querySelectorAll("table"))
            .filter(table => ResultControls.levelOf(table, root) > level)
            .forEach(table => this.collapse(table as HTMLTableElement));
    }

    /**
     * Gets how deep a table is nested in the tables of `root`: 1 for a table that is in no other
     * table. Whatever else is between a table and the table it is in does not count, so a table is
     * at the same level whether or not it is the content of a script's `DumpContainer`.
     */
    private static levelOf(table: Element, root: Element | DocumentFragment): number {
        let level = 1;

        for (let outer = table.parentElement?.closest("table");
             outer && root.contains(outer);
             outer = outer.parentElement?.closest("table")) {
            level++;
        }

        return level;
    }

    private querySelectorAll(selectors: string) {
        return Array.from(this.resultsElement.querySelectorAll(selectors))
    }
}
