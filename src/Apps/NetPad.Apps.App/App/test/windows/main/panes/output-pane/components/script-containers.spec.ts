import {DumpContainerUpdateMode, ScriptOutput, ScriptOutputContainerUpdate, Settings} from "@application/api";
import {DumpContainer} from "../../../../../../src/windows/main/panes/output-pane/components/dump-container";
import {ScriptContainers} from "../../../../../../src/windows/main/panes/output-pane/components/script-containers";

describe("A script's DumpContainer", () => {
    let output: DumpContainer;

    const text = (content: string) => `<div class="group text">${content}</div>`;

    const containerHtml = (id: string, version: number, content = "") =>
        `<div class="script-dump-container" data-container-id="${id}" data-container-version="${version}">${content}</div>`;

    const show = (body: string, order = 0) => {
        output.appendOutput(new ScriptOutput({kind: "Result", order, body, format: "Html"}));
    };

    const update = (id: string, version: number, mode: DumpContainerUpdateMode, body?: string, style?: string) => {
        output.appendOutput(new ScriptOutput({
            kind: "Result",
            order: 0,
            body,
            format: "Html",
            containerUpdate: new ScriptOutputContainerUpdate({containerId: id, version, mode, style})
        }));
    };

    const containers = (id: string) =>
        Array.from(output.element.querySelectorAll(`.script-dump-container[data-container-id="${id}"]`));

    const contentOf = (id: string) => containers(id).map(c => c.textContent);

    beforeEach(() => {
        jest.useFakeTimers();
        output = new DumpContainer(new Settings());
    });

    afterEach(() => {
        output.dispose();
        jest.useRealTimers();
    });

    test("is updated in place instead of adding output", () => {
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);
        show(text("after"));
        jest.runAllTimers();

        update("a", 1, "Replace", text("done"));

        expect(contentOf("a")).toEqual(["done"]);
        expect(output.element.children).toHaveLength(2);
        expect(containers("a")[0].getAttribute("data-container-version")).toBe("1");
    });

    test("can be emptied", () => {
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);
        jest.runAllTimers();

        update("a", 1, "Replace");

        expect(containers("a")[0].childNodes).toHaveLength(0);
    });

    test("keeps its content when content is appended", () => {
        show(`<div class="group">${containerHtml("a", 0, text("one"))}</div>`);
        jest.runAllTimers();

        update("a", 1, "Append", text("two"));
        update("a", 2, "Append", text("three"));

        expect(Array.from(containers("a")[0].children, c => c.textContent)).toEqual(["one", "two", "three"]);
    });

    test("ignores an update that is older than what it shows", () => {
        show(`<div class="group">${containerHtml("a", 5, text("newest"))}</div>`);
        jest.runAllTimers();

        update("a", 4, "Replace", text("stale"));
        update("a", 5, "Replace", text("stale"));

        expect(contentOf("a")).toEqual(["newest"]);
    });

    test("is updated before its output has been added to the page", () => {
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);

        update("a", 1, "Replace", text("done"));
        jest.runAllTimers();

        expect(contentOf("a")).toEqual(["done"]);
    });

    test("gets the updates that arrived before it did", () => {
        update("a", 1, "Replace", text("one"));
        update("a", 2, "Append", text("two"));

        show(`<div class="group">${containerHtml("a", 0, text("zero"))}</div>`);
        jest.runAllTimers();

        expect(Array.from(containers("a")[0].children, c => c.textContent)).toEqual(["one", "two"]);
    });

    test("gets early updates in the order of their versions, from the latest replacement on", () => {
        update("a", 1, "Append", text("one"));
        update("a", 5, "Append", text("five"));
        update("a", 3, "Replace", text("three"));
        update("a", 2, "Replace", text("two"));
        update("a", 4, "Append", text("four"));

        show(`<div class="group">${containerHtml("a", 0, text("zero"))}</div>`);
        jest.runAllTimers();

        expect(Array.from(containers("a")[0].children, c => c.textContent)).toEqual(["three", "four", "five"]);
    });

    test("waits for output that is held back until earlier output arrives", () => {
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`, 2);
        update("a", 1, "Replace", text("done"));
        jest.runAllTimers();

        expect(containers("a")).toHaveLength(0);

        show(text("first"), 1);
        jest.runAllTimers();

        expect(contentOf("a")).toEqual(["done"]);
    });

    test("is updated everywhere it was dumped", () => {
        show(`<div class="group">${containerHtml("a", 0)}</div>`);
        show(`<div class="group"><table><tbody><tr><td>${containerHtml("a", 0)}</td></tr></tbody></table></div>`);
        jest.runAllTimers();

        update("a", 1, "Replace", text("done"));

        expect(contentOf("a")).toEqual(["done", "done"]);
    });

    test("does not affect other containers", () => {
        show(`<div class="group">${containerHtml("a", 0, text("a"))}</div>`);
        show(`<div class="group">${containerHtml("b", 0, text("b"))}</div>`);
        jest.runAllTimers();

        update("b", 1, "Replace", text("changed"));

        expect(contentOf("a")).toEqual(["a"]);
        expect(contentOf("b")).toEqual(["changed"]);
    });

    test("can show another container, which can be updated too", () => {
        show(`<div class="group">${containerHtml("outer", 0)}</div>`);
        jest.runAllTimers();

        update("inner", 1, "Replace", text("inner content"));
        update("outer", 1, "Replace", `<div class="group">${containerHtml("inner", 0)}</div>`);
        expect(contentOf("inner")).toEqual(["inner content"]);

        update("inner", 2, "Replace", text("changed"));
        expect(contentOf("inner")).toEqual(["changed"]);
    });

    test("takes on the style of an update, and loses it when the update has none", () => {
        show(`<div class="group">${containerHtml("a", 0, text("content"))}</div>`);
        jest.runAllTimers();

        update("a", 1, "Style", undefined, "color: red");
        expect(containers("a")[0].getAttribute("style")).toBe("color: red");
        expect(contentOf("a")).toEqual(["content"]);

        update("a", 2, "Replace", text("changed"));
        expect(containers("a")[0].hasAttribute("style")).toBe(false);
    });

    test("renders the tables of an update like any other output", () => {
        show(`<div class="group">${containerHtml("a", 0)}</div>`);
        jest.runAllTimers();

        update("a", 1, "Replace",
            `<div class="group"><table><thead><tr class="table-info-header"><th>Car</th></tr></thead><tbody><tr><td>1</td></tr></tbody></table></div>`);

        const group = containers("a")[0].firstElementChild!;
        expect(group.classList.contains("has-table")).toBe(true);
        expect(group.querySelector("table")!.classList.contains("table")).toBe(true);
    });

    test("formats an error in its content once", () => {
        show(`<div class="group">${containerHtml("a", 0, `<div class="group error">Exception: it failed</div>`)}</div>`);
        jest.runAllTimers();

        expect(containers("a")[0].querySelectorAll(".error-title")).toHaveLength(1);

        update("a", 1, "Replace", `<div class="group error">Exception: it failed again</div>`);

        const titles = containers("a")[0].querySelectorAll(".error-title");
        expect(titles).toHaveLength(1);
        expect(titles[0].textContent).toBe("Exception");
    });

    test("forgets waiting updates when the output of a new run starts", () => {
        update("a", 1, "Replace", text("from the last run"));

        output.clearOutput(true);
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);
        jest.runAllTimers();

        expect(contentOf("a")).toEqual(["pending"]);
    });

    test("drops an update when its output was cleared", () => {
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);
        jest.runAllTimers();
        output.clearOutput();

        update("a", 1, "Replace", text("done"));
        jest.runAllTimers();

        expect(output.element.childNodes).toHaveLength(0);
    });

    test("gets the updates it missed when it is dumped again and another place already shows them", () => {
        show(`<div class="group">${containerHtml("a", 0, text("one"))}</div>`);
        jest.runAllTimers();

        update("a", 1, "Append", text("two"));
        update("a", 2, "Style", undefined, "color: red");
        update("a", 3, "Append", text("three"));

        // Dumped before the updates were made, but arriving after them.
        show(`<div class="group">${containerHtml("a", 0, text("one"))}</div>`);
        // Dumped after the first two updates were made.
        show(`<div class="group">${containerHtml("a", 2, text("one") + text("two"))}</div>`);
        jest.runAllTimers();

        expect(containers("a").map(c => Array.from(c.children, child => child.textContent)))
            .toEqual([["one", "two", "three"], ["one", "two", "three"], ["one", "two", "three"]]);
        expect(containers("a").map(c => c.getAttribute("data-container-version"))).toEqual(["3", "3", "3"]);
    });

    test("is no longer updated where its output was removed", () => {
        show(`<div class="group" id="removed">${containerHtml("a", 0, text("pending"))}</div>`);
        show(`<div class="group">${containerHtml("a", 0, text("pending"))}</div>`);
        jest.runAllTimers();

        const removed = output.element.querySelector("#removed")!;
        removed.remove();

        update("a", 1, "Replace", text("done"));

        expect(removed.textContent).toBe("pending");
        expect(contentOf("a")).toEqual(["done"]);
    });

    test("is still updated after the container it was shown in got other content", () => {
        show(`<div class="group">${containerHtml("outer", 0, `<div class="group">${containerHtml("inner", 0)}</div>`)}</div>`);
        show(`<div class="group">${containerHtml("inner", 0)}</div>`);
        jest.runAllTimers();

        update("outer", 1, "Replace", text("no inner container"));
        update("inner", 1, "Replace", text("changed"));

        expect(contentOf("inner")).toEqual(["changed"]);
        expect(contentOf("outer")).toEqual(["no inner container"]);
    });

    test("stands for the outputs it holds when the outputs of a view are listed", () => {
        show(`<div class="group titled"><div class="title">Title</div>${containerHtml("a", 0, text("one") + text("two"))}</div>`);
        show(`<div class="group"><table><tbody><tr><td>${containerHtml("b", 0, text("cell"))}</td></tr></tbody></table></div>`);
        jest.runAllTimers();

        const groups = ScriptContainers.outputGroupsIn(output.element);

        expect(groups).toHaveLength(3);
        expect(groups.slice(0, 2).map(g => g.textContent)).toEqual(["one", "two"]);
        expect(groups[2].querySelector(":scope > table")).not.toBeNull();
    });
});
