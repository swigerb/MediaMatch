import os
import sys
import time

import pyatspi


FILE_PATH = os.path.abspath(sys.argv[1])
FILE_NAME = os.path.basename(FILE_PATH)


def children(node):
    for index in range(node.childCount):
        yield node.getChildAtIndex(index)


def walk(node):
    yield node
    for child in children(node):
        yield from walk(child)


def text(node):
    values = [node.name or ""]
    try:
        values.append(node.queryText().getText(0, -1))
    except Exception:
        pass
    return "\n".join(values)


def wait_for(predicate, timeout, label):
    deadline = time.monotonic() + timeout
    last = None
    while time.monotonic() < deadline:
        last = predicate()
        if last:
            return last
        time.sleep(0.25)
    raise TimeoutError(f"Timed out waiting for {label}.")


def app():
    desktop = pyatspi.Registry.getDesktop(0)
    return next(
        (
            child
            for child in children(desktop)
            if "mediamatch" in (child.name or "").casefold()
        ),
        None,
    )


def find_node(root, predicate):
    return next((node for node in walk(root) if predicate(node)), None)


def action(node, label):
    try:
        node.queryAction().doAction(0)
        return
    except Exception as error:
        raise RuntimeError(f"Could not invoke {label}: {error}") from error


def set_text(node, value):
    try:
        node.queryEditableText().setTextContents(value)
        return
    except Exception as error:
        raise RuntimeError(f"Could not type into picker field: {error}") from error


def is_editable(node):
    try:
        node.queryEditableText()
        return True
    except Exception:
        return False


def find_app_control(name):
    media_match = wait_for(app, 30, "MediaMatch application")
    return wait_for(
        lambda: find_node(
            media_match,
            lambda node: (node.name or "").casefold() == name.casefold(),
        ),
        30,
        name,
    )


home = find_app_control("Home")
action(home, "Home navigation item")

load = find_app_control("Load files")
action(load, "Load files button")


def picker_dialog():
    desktop = pyatspi.Registry.getDesktop(0)
    for application in children(desktop):
        for node in walk(application):
            if node.getRole() == pyatspi.ROLE_FILE_CHOOSER:
                return node
            if (
                node.getRole() == pyatspi.ROLE_DIALOG
                and ("open" in (node.name or "").casefold()
                     or "file" in (node.name or "").casefold())
            ):
                return node
    return None


dialog = wait_for(picker_dialog, 30, "native file chooser")
filename = find_node(
    dialog,
    lambda node: (
        node.getRole() in (pyatspi.ROLE_ENTRY, pyatspi.ROLE_TEXT)
        and is_editable(node)
    ),
)
if filename is None:
    raise RuntimeError("Native file chooser has no editable filename/location control.")
set_text(filename, FILE_PATH)

open_button = find_node(
    dialog,
    lambda node: node.getRole() in (
        pyatspi.ROLE_PUSH_BUTTON,
        pyatspi.ROLE_BUTTON,
    ) and (node.name or "").casefold() in ("open", "select"),
)
if open_button is None:
    raise RuntimeError("Native file chooser has no Open/Select button.")
action(open_button, "native picker Open/Select button")

wait_for(
    lambda: find_node(
        app(),
        lambda node: FILE_NAME in text(node),
    ),
    30,
    "selected filename in rendered list",
)

preview = find_app_control("Preview")
action(preview, "Preview button")
wait_for(
    lambda: find_node(
        app(),
        lambda node: (
            "No match found from any provider" in text(node)
            or "Preview failed:" in text(node)
        ),
    ),
    60,
    "rendered preview result",
)

print(f"Linux native picker-to-preview smoke passed for {FILE_NAME}.")
