'result.json'
foreach ($theme in @('Light', 'Dark')) {
    foreach ($dimension in @('default', 'minimum', 'maximized')) {
        "$theme/$dimension.png"
        if ($dimension -eq 'default') {
            "$theme/inspect.json"
        } else {
            "$theme/$dimension-inspect.json"
        }
    }
}
