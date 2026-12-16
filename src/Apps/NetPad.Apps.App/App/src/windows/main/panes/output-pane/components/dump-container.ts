import {ScriptOutput, Settings} from "@application";
import {DisposableCollection, IDisposable, Util} from "@common";
import {ResultControls} from "./result-controls";
import {NavigationControls} from "./navigation-controls";
import {UiUtil} from "@common/utils/ui-util";
import {ScriptContainers} from "./script-containers";

export class DumpContainer implements IDisposable {
    public readonly element: HTMLElement;
    public navigationControls: NavigationControls;
    public resultControls: ResultControls;
    public scrollOnOutput = false;
    public textWrap = false;
    public lastOutputOrder = 0;             // The order of the last output message rendered
    public isEmpty = true;

    private renderQueue: Element[] = [];
    private lastRenderedOutput?: Element | null;

    // A queue to temporarily park output messages that should not be rendered yet because
    // they are not in the correct order and should wait to be rendered until previously emitted
    // messages arrive.
    private earlyMessagesOutputQueue: ScriptOutput[] = [];

    // The tables of dumps that arrive in parts and have not ended, by the id of the dump.
    private dumpsInParts = new Map<string, HTMLTableElement>();

    // Parts that arrived before the first part of their dump was rendered, by the id of the dump.
    private earlyParts = new Map<string, ScriptOutput[]>();

    // Whether the run that the output belongs to has ended. Output of a run can still arrive after it.
    private runEnded = false;
    private scrollTop = 0;
    private disposables = new DisposableCollection();

    // Updates the output of the DumpContainer objects a script dumped. Not to be confused with this
    // class, which holds all the output of a script.
    private scriptContainers: ScriptContainers;

    constructor(settings: Settings) {
        this.element = document.createElement("div");
        this.element.classList.add("dump-container");
        this.element.tabIndex = 0;
        this.disposables.add(() => this.element.remove());

        this.textWrap = settings.results.textWrap;

        this.navigationControls = new NavigationControls(this.element);

        this.resultControls = new ResultControls(this.element);
        this.disposables.add(() => this.resultControls.dispose());

        this.scriptContainers = new ScriptContainers(
            this.element,
            () => this.renderQueue,
            group => this.processGroup(group));
        this.disposables.add(() => this.scriptContainers.dispose());

        const token = UiUtil.confineSelectAllToElement(this.element);
        this.disposables.add(token);
    }


    public attachedToDom() {
        if (this.element.parentElement) {
            this.element.parentElement.scrollTop = this.scrollTop;
        }
    }

    public detachingFromDom() {
        this.scrollTop = this.element.parentElement?.scrollTop ?? 0;
    }

    public getHtml() {
        return this.element.innerHTML;
    }

    public setHtml(html: string) {
        this.clearOutput(true);
        this.appendHtml(html);
    }

    public appendOutput(output: ScriptOutput) {
        // An update to a script's DumpContainer changes output that is already rendered. It does not
        // take a place in the order of outputs.
        if (output.containerUpdate) {
            this.scriptContainers.update(output.containerUpdate, output.body ?? "");

            // Content that is added to a container is new output to whoever is following the output.
            if (output.containerUpdate.mode === "Append" && this.scrollOnOutput) {
                this.navigationControls.navigateBottom();
            }

            return;
        }

        // Parts after the first add rows to a dump that is already showing, they are not outputs of their own.
        if (output.part && output.part.index > 0) {
            this.appendPart(output);
            return;
        }

        // If output does not have an order
        if (!output.order || output.order <= 0) {
            this.appendHtml(output.body, output.elapsedMs);
            return;
        }

        // If output order is not the next one that should be outputted, add it to the pending queue
        if (output.order > 0 && output.order > (this.lastOutputOrder + 1)) {
            this.earlyMessagesOutputQueue.push(output);
            return;
        }

        // Append the output
        this.lastOutputOrder = output.order;
        this.appendHtml(output.body, output.elapsedMs);

        // Append any "early" outputs that come after this output
        let earlyOutputIx: number;
        do {
            earlyOutputIx = this.earlyMessagesOutputQueue.findIndex(o => o.order === this.lastOutputOrder + 1);
            if (earlyOutputIx >= 0) {
                const pendingOutput = this.earlyMessagesOutputQueue[earlyOutputIx];

                this.lastOutputOrder = pendingOutput.order;
                this.appendHtml(pendingOutput.body, pendingOutput.elapsedMs);

                this.earlyMessagesOutputQueue.splice(earlyOutputIx, 1);
            }
        }
        while (earlyOutputIx >= 0);
    }

    /**
     * Stops showing dumps that arrive in parts as still in progress. Call this when the script's run ends,
     * because a run that is stopped never sends the last part of such a dump.
     */
    public endDumpsInParts() {
        this.runEnded = true;

        for (const table of this.dumpsInParts.values()) {
            this.endDumpInParts(table);
        }
    }

    private endDumpInParts(table: HTMLTableElement) {
        if (!table.hasAttribute(ResultControls.dumpIdAttribute)) {
            return;
        }

        table.removeAttribute(ResultControls.dumpIdAttribute);

        // A dump that removes itself after a while does so counted from when it ended.
        const group = table.closest(".group");
        if (group) {
            this.resultControls.removeWhenDue(group);
        }
    }

    /**
     * Adds a part of a dump, other than its first, to the table of that dump.
     */
    private appendPart(output: ScriptOutput) {
        const part = output.part!;
        const table = this.dumpsInParts.get(part.id);

        if (!table) {
            // The first part is not rendered yet; it can be waiting for output that was emitted before it.
            const earlyParts = this.earlyParts.get(part.id);
            if (earlyParts) earlyParts.push(output);
            else this.earlyParts.set(part.id, [output]);
            return;
        }

        if (output.body) {
            const content = this.parseOutput(output.body);
            const rows = Array.from(content.children);

            (table.tBodies[0] ?? table.createTBody()).append(content);
            this.resultControls.rowsAdded(table, rows);
        }

        const itemCount = table.tHead?.querySelector(".item-count");
        if (itemCount && part.itemCountHtml) {
            itemCount.innerHTML = part.itemCountHtml;
        }

        if (part.isLast) {
            this.endDumpInParts(table);
            this.dumpsInParts.delete(part.id);
        }

        this.outputAppended();
    }

    /**
     * Finds the tables of dumps that are still arriving in parts, so that their later parts can be added
     * to them, and adds the parts that already arrived.
     */
    private trackDumpsInParts(content: DocumentFragment) {
        const tables = content.querySelectorAll<HTMLTableElement>(`table[${ResultControls.dumpIdAttribute}]`);

        for (const table of Array.from(tables)) {
            const dumpId = table.getAttribute(ResultControls.dumpIdAttribute)!;
            this.dumpsInParts.set(dumpId, table);

            const earlyParts = this.earlyParts.get(dumpId);
            if (!earlyParts) continue;

            this.earlyParts.delete(dumpId);
            earlyParts.forEach(part => this.appendPart(part));
        }

        // The first part of a dump can arrive after its run ended, and its last part might never come.
        // The dump still takes any later parts that do arrive.
        if (this.runEnded) {
            this.endDumpsInParts();
        }
    }

    protected mutateHtmlBeforeAppend(html: string) {
        return html;
    }

    protected beforeAppendHtml(documentFragment: DocumentFragment) {
        this.resultControls.bind(documentFragment);
    }

    /**
     * Parses the HTML of output and prepares its elements for being shown.
     */
    private parseOutput(html: string): DocumentFragment {
        const template = document.createElement("template");
        template.innerHTML = html;

        this.beforeAppendHtml(template.content);
        this.scriptContainers.bringUpToDate(template.content);

        return template.content;
    }

    /**
     * Call after output was added to what is showing.
     */
    private outputAppended() {
        if (this.scrollOnOutput) {
            this.navigationControls.navigateBottom();
        }

        this.afterAppendHtml();
    }

    private appendHtml(html: string | null | undefined, elapsedMs?: number) {
        if (!html) {
            return;
        }

        html = this.mutateHtmlBeforeAppend(html);

        const content = this.parseOutput(html);

        if (elapsedMs !== undefined && elapsedMs !== null) {
            DumpContainer.stampElapsed(content, elapsedMs);
        }

        if (html.includes(ResultControls.dumpIdAttribute)) {
            this.trackDumpsInParts(content);
        }

        const children = Array.from(content.children);
        if (!children.length)
            throw new Error("Empty DocumentFragment");

        this.isEmpty = false;

        let htmlToAppendToLastRenderedOutput: string = "";

        for (const child of children) {
            if (this.lastRenderedOutput && this.shouldAppendOutputChildToLastRenderedOutput(child, this.lastRenderedOutput)) {
                const childHtml = child.innerHTML;
                htmlToAppendToLastRenderedOutput += childHtml;
            } else {
                this.lastRenderedOutput = child;
                this.renderQueue.push(child);
            }
        }

        if (htmlToAppendToLastRenderedOutput) {
            this.lastRenderedOutput!.innerHTML = this.lastRenderedOutput!.innerHTML + htmlToAppendToLastRenderedOutput;

            this.outputAppended();
        }

        this.processRenderQueue();
    }

    protected afterAppendHtml() {
    }

    /**
     * Stamps a dump's header with how long after user code started it was emitted. A dump without a
     * header is not stamped.
     */
    private static stampElapsed(fragment: DocumentFragment, elapsedMs: number) {
        for (const group of Array.from(fragment.children)) {
            const table = group.querySelector<HTMLTableElement>(":scope > table");
            const typeLine = table && ResultControls.typeLine(table);
            if (!typeLine) continue;

            const stamp = document.createElement("span");
            stamp.className = "dump-elapsed";
            stamp.textContent = elapsedMs < 1 ? "at <1 ms" : `at ${elapsedMs} ms`;
            typeLine.row.append(stamp);
        }
    }

    private processRenderQueue = Util.debounce(this, () => {
        const batch = [...this.renderQueue.splice(0)];

        // The groups inside a script's DumpContainer were processed when they were created.
        for (const group of batch) {
            this.processGroup(group);
        }

        if (batch.length === 0) {
            return;
        }

        this.element.append(...batch);

        this.outputAppended();
    }, 5);

    /**
     * Finishes the rendering of a single output group: highlights code, formats errors and runs scripts.
     */
    private processGroup(group: Element) {
        if (group.classList.contains("code")) {
            const codeEl = group.querySelector("code");
            if (codeEl) {
                const lang = codeEl.getAttribute("language");
                const code = codeEl.textContent ?? "";

                if (code) {
                    import("highlight.js/lib/common") // remove to a prop
                        .then(m => m.default)
                        .then(hljs => {
                            codeEl.innerHTML = !lang || lang === "auto" || !hljs.autoDetection(lang)
                                ? hljs.highlightAuto(code).value
                                : hljs.highlight(code, {language: lang}).value;
                        });
                }
            }
        } else if (group.classList.contains("error")) {
            const first = group.childNodes[0];
            const firstTextContent = first?.textContent
            if (firstTextContent) {
                const ix = firstTextContent.indexOf(":");
                if (ix >= 0 && ix < firstTextContent.length - 1) {
                    const partOne = firstTextContent.substring(0, ix);
                    const partTwo = firstTextContent.substring(ix);

                    const spanOne = document.createElement("span");
                    spanOne.textContent = partOne;
                    spanOne.classList.add("error-title");

                    const spanTwo = document.createTextNode(partTwo);

                    first.replaceWith(spanOne, spanTwo);
                }
            }
        } else if (group.lastElementChild?.tagName.toLowerCase() === "script") {
            // Script tags cannot be injected as is, they must be recreated and appended to the DOM for
            // them to execute.
            const script = document.createElement("script");
            const code = document.createTextNode(group.textContent ?? "");
            script.appendChild(code);

            // Replace the previous script
            group.lastElementChild.remove();
            group.appendChild(script);
        }
    }

    protected beforeClearOutput() {
        this.resultControls.dispose();
    }

    /**
     * Clears output.
     * @param reset set to true if output order should be reset;
     * if we're clearing in preparation for a new list/group of outputs
     */
    public clearOutput(reset = false) {
        this.beforeClearOutput();
        this.scriptContainers.clear(reset);
        this.lastRenderedOutput = null;
        this.renderQueue.splice(0);
        this.element.innerHTML = "";
        this.isEmpty = true;

        if (reset) {
            this.lastOutputOrder = 0;
            this.earlyMessagesOutputQueue.splice(0);

            // These are kept unless a new run starts, so that parts of a dump that was cleared away
            // mid-run still find their table and do not pile up waiting for it.
            this.dumpsInParts.clear();
            this.earlyParts.clear();
            this.runEnded = false;
        }
    }

    private shouldAppendOutputChildToLastRenderedOutput(child: Element, lastRenderedOutput: Element) {
        if (!lastRenderedOutput || child.classList.contains("titled")) return false;

        const lastOutputIsInlinableGroupText = lastRenderedOutput.classList.contains("group")
            && lastRenderedOutput.classList.contains("text")
            && lastRenderedOutput.lastElementChild?.tagName.toLowerCase() !== "br";

        const childIsGroupText = child.classList.contains("group") && child.classList.contains("text");

        if (!(lastOutputIsInlinableGroupText && childIsGroupText)) return false;

        if ((lastRenderedOutput.classList.contains("error") && !child.classList.contains("error"))
            || (!lastRenderedOutput.classList.contains("error") && child.classList.contains("error"))) {
            return false;
        }

        return true;
    }

    public dispose() {
        this.disposables.dispose();
    }
}
