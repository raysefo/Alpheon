#Requires -Version 7.0
<#
Direct iyzico sandbox evidence only. This does not exercise Alpheon subscription checkout.
Run from the repository root after setting process-scoped sandbox credentials:
  pwsh -NoProfile -File tools/payments/Test-IyzicoSandbox.ps1
No production endpoint, product/subscription mutation, cancellation, or automatic retry.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$apiKey = [Environment]::GetEnvironmentVariable('ALPHEON_IYZICO_SANDBOX_API_KEY', 'Process')
$secretKey = [Environment]::GetEnvironmentVariable('ALPHEON_IYZICO_SANDBOX_SECRET_KEY', 'Process')
if ([string]::IsNullOrWhiteSpace($apiKey) -or [string]::IsNullOrWhiteSpace($secretKey) -or
    -not $apiKey.StartsWith('sandbox-', [StringComparison]::Ordinal) -or
    -not $secretKey.StartsWith('sandbox-', [StringComparison]::Ordinal)) {
    throw 'İki süreç ortam anahtarı da gerekli ve sandbox- önekiyle başlamalıdır; HTTP isteği gönderilmedi.'
}

$baseUrl = 'https://sandbox-api.iyzipay.com'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$reportPath = Join-Path $repoRoot 'output/verification/iyzico-sandbox-20260926/provider-results.json'
$startedAt = [DateTimeOffset]::UtcNow.ToString('o')
$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$handler.UseCookies = $false
$client = [System.Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(20)

function Safe-Text([object]$value) {
    if ($null -eq $value) { return $null }
    $safe = [string]$value
    foreach ($sensitive in @($apiKey, $secretKey)) {
        if (-not [string]::IsNullOrEmpty($sensitive)) { $safe = $safe.Replace($sensitive, '[redacted]') }
    }
    $safe = [regex]::Replace($safe, '(?<!\d)(?:\d[ -]?){13,19}(?!\d)', '[card-redacted]')
    $safe = [regex]::Replace($safe, '[\x00-\x1f\x7f]', ' ')
    if ($safe.Length -gt 240) { $safe = $safe.Substring(0, 240) }
    return $safe
}

function Field($data, [string]$name) {
    if ($null -eq $data -or -not $data.Contains($name)) { return $null }
    return $data[$name]
}

function Invoke-Sandbox([string]$method, [string]$pathAndQuery, $payload) {
    $body = if ($null -eq $payload) { '' } else { ConvertTo-Json -InputObject $payload -Depth 12 -Compress }
    $signedPath = $pathAndQuery.Split('?')[0]
    $randomKey = [guid]::NewGuid().ToString('N')
    $hmac = [System.Security.Cryptography.HMACSHA256]::new([Text.Encoding]::UTF8.GetBytes($secretKey))
    try {
        $digest = $hmac.ComputeHash([Text.Encoding]::UTF8.GetBytes($randomKey + $signedPath + $body))
    } finally { $hmac.Dispose() }
    $signature = [Convert]::ToHexString($digest).ToLowerInvariant()
    $authPlain = "apiKey:$apiKey&randomKey:$randomKey&signature:$signature"
    $authorization = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($authPlain))
    $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($method), $baseUrl + $pathAndQuery)
    $request.Headers.TryAddWithoutValidation('Authorization', "IYZWSv2 $authorization") | Out-Null
    $request.Headers.TryAddWithoutValidation('x-iyzi-rnd', $randomKey) | Out-Null
    if ($method -eq 'POST') {
        $request.Content = [System.Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
    }
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        try {
            $httpStatus = [int]$response.StatusCode
            if ($httpStatus -ge 300 -and $httpStatus -lt 400) {
                return [ordered]@{ httpStatus = $httpStatus; status = 'redirect_blocked'; errorCode = $null; errorGroup = $null; errorMessage = 'Yönlendirme engellendi.'; paymentId = $null; fraudStatus = $null; paidPrice = $null; currency = $null; exceptionType = $null }
            }
            $raw = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $data = try { ConvertFrom-Json -InputObject $raw -AsHashtable } catch { $null }
            return [ordered]@{
                httpStatus = $httpStatus
                status = Safe-Text (Field $data 'status')
                errorCode = Safe-Text (Field $data 'errorCode')
                errorGroup = Safe-Text (Field $data 'errorGroup')
                errorMessage = Safe-Text (Field $data 'errorMessage')
                paymentId = Safe-Text (Field $data 'paymentId')
                fraudStatus = Safe-Text (Field $data 'fraudStatus')
                paidPrice = Safe-Text (Field $data 'paidPrice')
                currency = Safe-Text (Field $data 'currency')
                exceptionType = $null
            }
        } finally { $response.Dispose() }
    } catch {
        return [ordered]@{ httpStatus = $null; status = 'request_error'; errorCode = $null; errorGroup = $null; errorMessage = $null; paymentId = $null; fraudStatus = $null; paidPrice = $null; currency = $null; exceptionType = $_.Exception.GetType().Name }
    } finally { $request.Dispose() }
}

function New-PaymentPayload([string]$cardNumber) {
    $conversationId = 'alp-sandbox-' + [guid]::NewGuid().ToString('N')
    $address = [ordered]@{ address = 'Test'; contactName = 'Test User'; city = 'Istanbul'; country = 'Turkey' }
    return [ordered]@{
        locale = 'tr'; conversationId = $conversationId; price = '1'; paidPrice = '1'; currency = 'TRY'; installment = 1
        basketId = $conversationId; paymentGroup = 'PRODUCT'; paymentChannel = 'WEB'
        paymentCard = [ordered]@{ cardHolderName = 'Sandbox Test'; cardNumber = $cardNumber; expireMonth = '12'; expireYear = '2030'; cvc = '123'; registerCard = 0 }
        buyer = [ordered]@{ id = 'sandbox-test'; name = 'Test'; surname = 'User'; gsmNumber = '+905350000000'; email = 'test@example.com'; identityNumber = '74300864791'; registrationAddress = 'Test'; city = 'Istanbul'; country = 'Turkey'; ip = '127.0.0.1' }
        shippingAddress = $address; billingAddress = $address
        basketItems = @([ordered]@{ id = 'sandbox-item'; name = 'Sandbox test'; category1 = 'Test'; itemType = 'VIRTUAL'; price = '1' })
    }
}

$cases = @(
    @{ id = 'success'; card = '5528790000000008'; expected = 'success'; group = $null; source = 'official' },
    @{ id = 'insufficient'; card = '4111111111111129'; expected = 'failure'; group = 'NOT_SUFFICIENT_FUNDS'; source = 'official' },
    @{ id = 'user_do_not_honour'; card = '4111111111111128'; expected = 'unknown'; group = $null; source = 'user_label_unlisted' },
    @{ id = 'user_invalid_transaction'; card = '4111111111111127'; expected = 'unknown'; group = $null; source = 'user_label_unlisted' },
    @{ id = 'user_lost_or_stolen'; card = '4111111111111126'; expected = 'unknown'; group = $null; source = 'user_label_unlisted' },
    @{ id = 'user_expired'; card = '4111111111111125'; expected = 'unknown'; group = $null; source = 'user_label_unlisted' },
    @{ id = 'official_do_not_honour'; card = '4129111111111111'; expected = 'failure'; group = 'DO_NOT_HONOUR'; source = 'official' },
    @{ id = 'official_invalid_transaction'; card = '4128111111111112'; expected = 'failure'; group = 'INVALID_TRANSACTION'; source = 'official' },
    @{ id = 'official_lost'; card = '4127111111111113'; expected = 'failure'; group = 'LOST_CARD'; source = 'official' },
    @{ id = 'official_stolen'; card = '4126111111111114'; expected = 'failure'; group = 'STOLEN_CARD'; source = 'official' },
    @{ id = 'official_expired'; card = '4125111111111115'; expected = 'failure'; group = 'EXPIRED_CARD'; source = 'official' }
)

$report = [ordered]@{
    startedAtUtc = $startedAt; scope = 'direct_iyzico_sandbox_provider_only'; endpoint = $baseUrl
    subscriptionE2E = $false; currency = 'TRY'; amount = '1'; results = @()
}

try {
    $query = '?conversationId=' + [guid]::NewGuid().ToString('N') + '&locale=tr&page=1&count=10'
    $products = Invoke-Sandbox 'GET' ('/v2/subscription/products' + $query) $null
    $report.results += [ordered]@{ case = 'subscription_products_list'; httpStatus = $products.httpStatus; status = $products.status; errorCode = $products.errorCode; errorGroup = $products.errorGroup; errorMessage = $products.errorMessage; exceptionType = $products.exceptionType }
    Write-Host ("products: HTTP {0}, status={1}, code={2}, group={3}, message={4}" -f $products.httpStatus, $products.status, $products.errorCode, $products.errorGroup, $products.errorMessage)

    $bin = Invoke-Sandbox 'POST' '/payment/bin/check' ([ordered]@{ locale = 'tr'; conversationId = [guid]::NewGuid().ToString('N'); binNumber = '552879' })
    $report.results += [ordered]@{ case = 'bin_check'; httpStatus = $bin.httpStatus; status = $bin.status; errorCode = $bin.errorCode; errorGroup = $bin.errorGroup; errorMessage = $bin.errorMessage; exceptionType = $bin.exceptionType }
    Write-Host ("BIN: HTTP {0}, status={1}, code={2}, group={3}, message={4}" -f $bin.httpStatus, $bin.status, $bin.errorCode, $bin.errorGroup, $bin.errorMessage)

    foreach ($case in $cases) {
        $payment = Invoke-Sandbox 'POST' '/payment/auth' (New-PaymentPayload $case.card)
        $reasonVerified = $case.expected -eq 'failure' -and $payment.status -eq 'failure' -and $payment.errorGroup -eq $case.group
        $outcome = if ($case.expected -eq 'success') {
            if ($payment.status -eq 'success' -and $payment.paymentId) { 'payment_accepted' } else { 'unexpected_or_unverified' }
        } elseif ($case.expected -eq 'unknown') { 'observed_unlisted_card' }
        elseif ($reasonVerified) { 'expected_reason_verified' }
        else { 'reason_unverified' }
        $row = [ordered]@{ case = $case.id; cardLast4 = $case.card.Substring($case.card.Length - 4); fixtureSource = $case.source; expectedStatus = $case.expected; expectedErrorGroup = $case.group; reasonVerified = [bool]$reasonVerified; outcome = $outcome; httpStatus = $payment.httpStatus; status = $payment.status; errorCode = $payment.errorCode; errorGroup = $payment.errorGroup; errorMessage = $payment.errorMessage; paymentId = $payment.paymentId; exceptionType = $payment.exceptionType }
        $report.results += $row
        Write-Host ("{0} ****{1}: HTTP {2}, status={3}, group={4}, code={5}, message={6}, outcome={7}" -f $case.id, $row.cardLast4, $row.httpStatus, $row.status, $row.errorGroup, $row.errorCode, $row.errorMessage, $outcome)
        if ($case.id -eq 'success' -and $payment.status -eq 'success' -and $payment.paymentId) {
            $detail = Invoke-Sandbox 'POST' '/payment/detail' ([ordered]@{ locale = 'tr'; conversationId = [guid]::NewGuid().ToString('N'); paymentId = $payment.paymentId })
            [decimal]$detailAmount = 0
            $amountIsOne = [decimal]::TryParse(
                [string]$detail.paidPrice,
                [Globalization.NumberStyles]::Number,
                [Globalization.CultureInfo]::InvariantCulture,
                [ref]$detailAmount) -and $detailAmount -eq [decimal]1
            $verified = $detail.status -eq 'success' -and
                $detail.paymentId -eq $payment.paymentId -and
                $detail.fraudStatus -eq '1' -and
                $amountIsOne -and $detail.currency -eq 'TRY'
            $report.results += [ordered]@{ case = 'success_payment_detail'; verified = [bool]$verified; httpStatus = $detail.httpStatus; status = $detail.status; errorCode = $detail.errorCode; errorGroup = $detail.errorGroup; errorMessage = $detail.errorMessage; paymentId = $detail.paymentId; fraudStatus = $detail.fraudStatus; paidPrice = $detail.paidPrice; currency = $detail.currency; exceptionType = $detail.exceptionType }
            Write-Host ("payment detail: HTTP {0}, status={1}, code={2}, group={3}, message={4}, paidPrice={5}, currency={6}, verified={7}" -f $detail.httpStatus, $detail.status, $detail.errorCode, $detail.errorGroup, $detail.errorMessage, $detail.paidPrice, $detail.currency, $verified)
        }
    }
} finally {
    $report['finishedAtUtc'] = [DateTimeOffset]::UtcNow.ToString('o')
    $directory = Split-Path -Parent $reportPath
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $json = ConvertTo-Json -InputObject $report -Depth 8
    [IO.File]::WriteAllText($reportPath, $json, [Text.UTF8Encoding]::new($false))
    $client.Dispose()
    $handler.Dispose()
    Write-Host "Rapor: $reportPath"
}
