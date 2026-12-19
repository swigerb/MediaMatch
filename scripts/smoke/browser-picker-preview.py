import os
import tempfile
import time
import urllib.request

from playwright.sync_api import expect, sync_playwright


APP_URL = os.environ.get("MEDIAMATCH_BROWSER_URL", "http://127.0.0.1:5000")


def accessible_text(page):
    return page.evaluate(
        """
        () => {
            const labels = [...document.querySelectorAll('[aria-label]')]
                .map(element => element.getAttribute('aria-label') ?? '')
                .join('\\n');
            return `${document.body.innerText}\\n${labels}`;
        }
        """
    )


def control(page, automation_id, accessible_name):
    locator = page.locator(
        f'[xamlautomationid="{automation_id}"], '
        f'[aria-label="{accessible_name}"]'
    ).first
    locator.wait_for(state="attached", timeout=120_000)
    return locator


def activate(locator):
    locator.focus()
    locator.press("Enter")


def enable_accessibility(page):
    accessibility = page.locator("#uno-enable-accessibility")
    accessibility.wait_for(state="attached", timeout=120_000)
    accessibility.evaluate("(element) => element.click()")


def wait_for_server(url, timeout=60):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        try:
            with urllib.request.urlopen(url, timeout=2):
                return
        except OSError:
            time.sleep(0.25)
    raise TimeoutError(f"Browser app did not start at {url}")


def main():
    wait_for_server(APP_URL)

    with tempfile.NamedTemporaryFile(
        suffix=".mkv", prefix="MediaMatch.Smoke.2026.", delete=False
    ) as sample:
        sample_path = sample.name
        sample.write(b"browser picker smoke")

    sample_name = os.path.basename(sample_path)
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.launch(
                executable_path="/usr/bin/google-chrome",
                headless=True,
                args=["--no-sandbox", "--disable-dev-shm-usage"],
            )
            page = browser.new_page(viewport={"width": 1280, "height": 900})
            page.add_init_script(
                """
                Object.defineProperty(window, 'showOpenFilePicker', {
                    value: undefined,
                    configurable: true
                });
                """
            )
            page.goto(APP_URL, wait_until="domcontentloaded")
            enable_accessibility(page)

            rename = control(page, "MainNavigationHome", "Rename page")
            expect(rename).to_have_attribute("aria-label", "Rename page")
            activate(rename)

            upload = control(page, "UploadFilesButton", "Upload files")
            with page.expect_file_chooser(timeout=30_000) as chooser_info:
                activate(upload)
            chooser_info.value.set_files(sample_path)

            page.wait_for_function(
                "(name) => "
                "(`${document.body.innerText}\\n` + "
                "[...document.querySelectorAll('[aria-label]')]"
                ".map(element => element.getAttribute('aria-label') ?? '')"
                ".join('\\n')).includes(name)",
                arg=sample_name,
                timeout=30_000,
            )

            preview = control(page, "PreviewButton", "Preview")
            activate(preview)
            page.wait_for_function(
                "() => {"
                "const text = `${document.body.innerText}\\n` + "
                "[...document.querySelectorAll('[aria-label]')]"
                ".map(element => element.getAttribute('aria-label') ?? '')"
                ".join('\\n');"
                "return text.includes('No match found from any provider') "
                "|| text.includes('Preview failed:');"
                "}",
                timeout=60_000,
            )

            preview_result = accessible_text(page)
            if "Preview failed:" in preview_result:
                raise RuntimeError(f"Browser preview failed: {preview_result}")
            if "No match found from any provider" not in preview_result:
                raise RuntimeError(
                    f"Browser preview returned an unexpected result: {preview_result}"
                )

            print(f"Browser picker-to-preview smoke passed for {sample_name}.")
            browser.close()
    finally:
        os.unlink(sample_path)


if __name__ == "__main__":
    main()
