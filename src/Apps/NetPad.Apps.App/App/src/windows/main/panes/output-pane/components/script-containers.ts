import {ScriptOutputContainerUpdate} from "@application";
import {ResultControls} from "./result-controls";

interface IContainerUpdate {
    update: ScriptOutputContainerUpdate;
    html: string;
}

interface ITrackedContainer {
    // The elements that show the container. A container is shown once for every time it was dumped.
    elements: Set<Element>;

    // The updates an element needs to catch up when it shows an earlier version of the container, in the
    // order of their versions. An update is not part of the ordered sequence of outputs, so it can
    // arrive before an output that shows its container as it was before the update.
    updates: IContainerUpdate[];
}

/**
 * Keeps the output of the `DumpContainer` objects a script dumped up to date. A script's `DumpContainer`
 * is rendered as an element that carries the container's ID and the version of the content it shows;
 * each change the script makes to the container afterward arrives as an update for that ID.
 */
export class ScriptContainers {
    public static readonly selector = ".script-dump-container";
    private static readonly idAttribute = "data-container-id";
    private static readonly versionAttribute = "data-container-version";

    private readonly containers = new Map<string, ITrackedContainer>();

    // The controls bound to the content that updates put in each container.
    private readonly contentControls = new Map<Element, ResultControls>();

    // Tells when output leaves the page, for example output that is only shown for a while.
    private readonly removedOutputObserver: MutationObserver;

    /**
     * @param resultsElement The element that holds all rendered output.
     * @param unrenderedOutput Gets the output that is waiting to be added to `resultsElement`.
     * @param processGroup Finishes the rendering of a single output group.
     */
    constructor(
        private readonly resultsElement: HTMLElement,
        private readonly unrenderedOutput: () => Element[],
        private readonly processGroup: (group: Element) => void) {

        this.removedOutputObserver = new MutationObserver(changes => {
            for (const change of changes) {
                change.removedNodes.forEach(output => {
                    if (output instanceof Element) {
                        this.releaseContent(output);
                    }
                });
            }
        });

        this.removedOutputObserver.observe(resultsElement, {childList: true});
    }

    public dispose() {
        this.removedOutputObserver.disconnect();
        this.clear(true);
    }

    /**
     * Gets the output groups that are the content of the containers in `root`.
     */
    private static contentGroupsIn(root: DocumentFragment): Element[] {
        return Array.from(root.querySelectorAll(`${ScriptContainers.selector} > .group`));
    }

    /**
     * Gets the outputs directly in `root`, each of which is a group. A group that only wraps a
     * container stands for the outputs in that container, so those are returned in its place.
     */
    public static outputGroupsIn(root: Element): Element[] {
        return Array.from(root.querySelectorAll(":scope > .group")).flatMap(group => {
            const container = group.querySelector(`:scope > ${ScriptContainers.selector}`);
            return container ? ScriptContainers.outputGroupsIn(container) : [group];
        });
    }

    /**
     * Applies an update to every element that shows its container, and keeps it for the elements that
     * are added later.
     */
    public update(update: ScriptOutputContainerUpdate, html: string) {
        const container = this.track(update.containerId);

        ScriptContainers.keep(container, {update, html});

        // A copy, because the content of an update can show the container it is for.
        for (const element of Array.from(container.elements)) {
            if (this.isInOutput(element)) {
                this.apply(element, update, html);
            } else {
                // It left the page in a way that went unnoticed.
                this.release(element);
            }
        }
    }

    /**
     * Finishes the rendering of the containers in new output: their content is processed like any
     * other output, they are brought up to date with the updates that arrived before they did, and
     * the updates that arrive from now on are applied to them.
     */
    public bringUpToDate(content: DocumentFragment) {
        ScriptContainers.contentGroupsIn(content).forEach(group => this.processGroup(group));

        for (const element of Array.from(content.querySelectorAll(ScriptContainers.selector))) {
            // An update that was just applied can have replaced the content this container was in.
            if (!content.contains(element)) {
                continue;
            }

            const container = this.track(ScriptContainers.idOf(element));
            container.elements.add(element);

            const shownVersion = ScriptContainers.versionOf(element);

            for (const {update, html} of container.updates) {
                if (update.version > shownVersion) {
                    this.apply(element, update, html);
                }
            }
        }
    }

    /**
     * Forgets the output that was rendered.
     * @param reset set to true to also forget the updates that arrived, which is right when the output
     * of a new run is about to arrive.
     */
    public clear(reset: boolean) {
        this.contentControls.forEach(controls => controls.dispose());
        this.contentControls.clear();

        if (reset) {
            this.containers.clear();
        } else {
            this.containers.forEach(container => container.elements.clear());
        }
    }

    private track(containerId: string): ITrackedContainer {
        let container = this.containers.get(containerId);

        if (!container) {
            container = {elements: new Set<Element>(), updates: []};
            this.containers.set(containerId, container);
        }

        return container;
    }

    /**
     * Keeps an update for the elements that are added later, along with only the earlier updates such
     * an element still needs once it has this one.
     */
    private static keep(container: ITrackedContainer, kept: IContainerUpdate) {
        const updates = container.updates;
        const latest = updates[updates.length - 1];

        // Updates almost always arrive in the order of their versions. All that an update which keeps
        // the content can supersede then is a change of style, which is the latest update if it is
        // there at all, because every update after it would have superseded it.
        if (kept.update.mode !== "Replace" && (!latest || kept.update.version > latest.update.version)) {
            if (latest?.update.mode === "Style") {
                updates.pop();
            }

            updates.push(kept);
            return;
        }

        if (updates.some(other => ScriptContainers.supersedes(other.update, kept.update))) {
            return;
        }

        container.updates = updates.filter(other => !ScriptContainers.supersedes(kept.update, other.update));
        container.updates.push(kept);
        container.updates.sort((a, b) => a.update.version - b.update.version);
    }

    /**
     * Whether an earlier update no longer needs to be applied once a later one is. A replacement makes
     * every earlier update pointless, and since every update carries the container's style, so does any
     * update for an earlier change of style.
     */
    private static supersedes(later: ScriptOutputContainerUpdate, earlier: ScriptOutputContainerUpdate): boolean {
        return later.version > earlier.version && (later.mode === "Replace" || earlier.mode === "Style");
    }

    private isInOutput(element: Element): boolean {
        return this.resultsElement.contains(element)
            || this.unrenderedOutput().some(output => output.contains(element));
    }

    private apply(target: Element, update: ScriptOutputContainerUpdate, html: string) {
        // The container already shows this change, or a later one.
        if (update.version <= ScriptContainers.versionOf(target)) {
            return;
        }

        target.setAttribute(ScriptContainers.versionAttribute, String(update.version));

        if (update.style) {
            target.setAttribute("style", update.style);
        } else {
            target.removeAttribute("style");
        }

        if (update.mode === "Style") {
            return;
        }

        if (update.mode === "Replace") {
            this.releaseContent(target);
            target.replaceChildren(this.createContent(target, html));
        } else {
            target.append(this.createContent(target, html));
        }
    }

    private createContent(target: Element, html: string): DocumentFragment {
        const template = document.createElement("template");
        template.innerHTML = html;
        const content = template.content;

        // The content gets controls of its own, so that they can be disposed of when it is replaced.
        let controls = this.contentControls.get(target);
        if (!controls) {
            controls = new ResultControls(this.resultsElement);
            this.contentControls.set(target, controls);
        }

        controls.bind(content);

        Array.from(content.children).forEach(group => this.processGroup(group));

        // The new content can have containers of its own.
        this.bringUpToDate(content);

        return content;
    }

    /**
     * Stops updating an element that no longer shows its container.
     */
    private release(element: Element) {
        this.releaseContent(element);
        this.containers.get(ScriptContainers.idOf(element))?.elements.delete(element);
    }

    /**
     * Lets go of what is kept for the content of an element, which is about to be replaced or is gone.
     */
    private releaseContent(element: Element) {
        this.contentControls.get(element)?.dispose();
        this.contentControls.delete(element);

        element.querySelectorAll(ScriptContainers.selector).forEach(nested => this.release(nested));
    }

    private static idOf(container: Element): string {
        return container.getAttribute(ScriptContainers.idAttribute) ?? "";
    }

    private static versionOf(container: Element): number {
        return Number(container.getAttribute(ScriptContainers.versionAttribute) ?? 0);
    }
}
