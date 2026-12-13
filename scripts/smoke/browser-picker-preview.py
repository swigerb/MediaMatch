import os
import tempfile
import time
import urllib.request

from selenium import webdriver
from selenium.webdriver.common.by import By
from selenium.webdriver.chrome.options import Options
from selenium.webdriver.chrome.service import Service
from selenium.common.exceptions import TimeoutException
from selenium.webdriver.support.ui import WebDriverWait


APP_URL = os.environ.get("MEDIAMATCH_BROWSER_URL", "http://127.0.0.1:5000")
CHROMEDRIVER = os.environ["CHROMEWEBDRIVER"]
if os.path.isdir(CHROMEDRIVER):
    CHROMEDRIVER = os.path.join(CHROMEDRIVER, "chromedriver")


def accessible_text(driver):
    return driver.execute_script(
        """
        const labels = [...document.querySelectorAll('[aria-label]')]
            .map(element => element.getAttribute('aria-label') ?? '')
            .join('\\n');
        return `${document.body.innerText}\\n${labels}`;
        """
    )


def click_by_automation_id(driver, automation_id, accessible_name):
    try:
        element = WebDriverWait(driver, 120).until(
            lambda current: next(
                (
                    match
                    for match in current.find_elements(
                        By.CSS_SELECTOR,
                        (
                            f'[xamlautomationid="{automation_id}"], '
                            f'[aria-label="{accessible_name}"]'
                        ),
                    )
                    if match.is_enabled()
                ),
                None,
            )
        )
    except TimeoutException:
        print(driver.page_source[:20000])
        print(accessible_text(driver))
        raise
    driver.execute_script("arguments[0].click()", element)
    return element


def enable_accessibility(driver):
    WebDriverWait(driver, 120).until(
        lambda current: current.execute_script(
            "return document.getElementById('uno-enable-accessibility') !== null"
        )
    )
    driver.execute_script(
        "document.getElementById('uno-enable-accessibility').click()"
    )


def navigate_home(driver):
    home = WebDriverWait(driver, 30).until(
        lambda current: current.find_element(
            By.CSS_SELECTOR, '[role="option"][aria-label="Home"]'
        )
    )
    driver.execute_script("arguments[0].click()", home)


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
    options = Options()
    options.add_argument("--headless=new")
    options.add_argument("--no-sandbox")
    options.add_argument("--disable-dev-shm-usage")
    options.add_argument("--window-size=1280,900")

    driver = webdriver.Chrome(service=Service(CHROMEDRIVER), options=options)
    try:
        driver.execute_cdp_cmd(
            "Page.addScriptToEvaluateOnNewDocument",
            {
                "source": (
                    "Object.defineProperty(window, 'showOpenFilePicker', "
                    "{ value: undefined, configurable: true });"
                )
            },
        )
        wait_for_server(APP_URL)
        driver.get(APP_URL)
        enable_accessibility(driver)
        navigate_home(driver)

        with tempfile.NamedTemporaryFile(
            suffix=".mkv", prefix="MediaMatch.Smoke.2026.", delete=False
        ) as sample:
            sample_path = sample.name
            sample.write(b"browser picker smoke")

        sample_name = os.path.basename(sample_path)
        try:
            click_by_automation_id(
                driver, "UploadFilesButton", "Upload files"
            )
            file_input = WebDriverWait(driver, 30).until(
                lambda current: current.find_element(By.CSS_SELECTOR, 'input[type="file"]')
            )
            file_input.send_keys(sample_path)

            WebDriverWait(driver, 30).until(
                lambda current: sample_name in accessible_text(current)
            )

            click_by_automation_id(driver, "PreviewButton", "Preview")
            WebDriverWait(driver, 60).until(
                lambda current: any(
                    marker in accessible_text(current)
                    for marker in (
                        "No match found from any provider",
                        "Preview failed:",
                    )
                )
            )

            print(
                f"Browser picker-to-preview smoke passed for {sample_name}."
            )
        finally:
            os.unlink(sample_path)
    finally:
        driver.quit()


if __name__ == "__main__":
    main()
