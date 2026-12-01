param(
    [string]$BaseUrl = 'http://127.0.0.1:17325',
    [string]$BearerToken = ''
)

$ErrorActionPreference = 'Stop'

$headers = @{ 'Content-Type' = 'application/json' }
if ($BearerToken) {
    $headers['Authorization'] = "Bearer $BearerToken"
}

Write-Output "=== 1. GET $BaseUrl/health ==="
$health = Invoke-RestMethod -Uri "$BaseUrl/health" -Method Get -Headers $headers
$health | ConvertTo-Json -Depth 5

Write-Output "=== 2. POST $BaseUrl/mcp (initialize) ==="
$initBody = '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"ps-live-probe","version":"0.1.0"}}}'
$init = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $initBody
$init | ConvertTo-Json -Depth 5

Write-Output "=== 3. POST $BaseUrl/mcp (tools/list) ==="
$listBody = '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'
$list = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $listBody
$list | ConvertTo-Json -Depth 6

Write-Output "=== 4. POST $BaseUrl/mcp (ps_get_game_state) ==="
$stateBody = '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ps_get_game_state","arguments":{}}}'
$state = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $stateBody
$state | ConvertTo-Json -Depth 6

Write-Output "=== 5. POST $BaseUrl/mcp (ps_poll_events) ==="
$pollBody = '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"ps_poll_events","arguments":{"since_seq":0,"include_unity_logs":true,"limit":20}}}'
$poll = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $pollBody
$poll | ConvertTo-Json -Depth 6

Write-Output "=== 6. POST $BaseUrl/mcp (ps_query_ui) ==="
$uiBody = '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"ps_query_ui","arguments":{"only_interactable":true,"limit":15}}}'
$ui = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $uiBody
$ui | ConvertTo-Json -Depth 6

Write-Output "=== 7. POST $BaseUrl/mcp (ps_query_interactables) ==="
$intBody = '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"ps_query_interactables","arguments":{"limit":15}}}'
$inter = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $intBody
$inter | ConvertTo-Json -Depth 6

Write-Output "=== 8. POST $BaseUrl/mcp (ps_list_inventories) ==="
$invBody = '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"ps_list_inventories","arguments":{"only_visible":true}}}'
$inv = Invoke-RestMethod -Uri "$BaseUrl/mcp" -Method Post -Headers $headers -Body $invBody
$inv | ConvertTo-Json -Depth 6
