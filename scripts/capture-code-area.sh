#!/usr/bin/env bash
# Renders the code area's screenshot set (docs/code-area.md, "Proof") with the real engine on the fixture repository:
# dark and light at 1280 x 800, plus the references panel at 1920 with the right pane open.
#
# Usage: scripts/capture-code-area.sh [output-directory]   (default: docs/screenshots/code-area)
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
out="${1:-$here/docs/screenshots/code-area}"
repo="$("$here/scripts/fixture-repo.sh")"
if command -v cygpath >/dev/null 2>&1; then repo="$(cygpath -w "$repo")"; out="$(cygpath -w "$out")"; fi
mkdir -p "$out"
dotnet build "$here/src/Lumen.App" -v q -nologo >/dev/null

# Each chunk is one run of the app: a fresh review, so one chunk's state never leaks into the next.
reading='filepath:src/Shop.Web/Services/InvoiceExportService.cs,symbols,fullfile,scroll:18,shot:{t}-semantic-colours,changes,shot:{t}-semantic-colours-diff,zoom:150,shot:{t}-zoom-150,zoomreset,filepath:src/Shop.Web/Pages/Shared/_OrderLines.cshtml,symbols,changes,shot:{t}-word-diff,split,shot:{t}-word-diff-split,split,tabsample,shot:{t}-tabs-synthetic-sample,filepath:src/Shop.Web/Services/InvoiceService.cs,symbols,changes,goto:35,shot:{t}-go-to-line,gotobar:b12,shot:{t}-go-to-line-bar,closebars,find:Invoice,findcase,findword,shot:{t}-find-match-case-whole-word,closebars,findregex:Get\w+Async,shot:{t}-find-regex,findregex:(Get,shot:{t}-find-regex-error,closebars,fullfile,occurrence:query,shot:{t}-occurrences,collapse,shot:{t}-outlining-collapsed-to-definitions,foldall,foldall,scroll:38,shot:{t}-sticky-header,changes,rightpane:on,wrap,narrow:1040,shot:{t}-word-wrap'
navigation='filepath:src/Shop.Web/Services/InvoiceExportService.cs,symbols,changes,ctrlhover:GetInvoicesForPeriodAsync,shot:{t}-go-to-definition,definition:GetInvoicesForPeriodAsync,shot:{t}-definition-changed-in-change,back,shot:{t}-back-forward,peek:GetInvoicesForPeriodAsync,shot:{t}-peek-definition,closepeek,split,peek:GetInvoicesForPeriodAsync,shot:{t}-peek-definition-split,closepeek,split,hover:GetInvoicesForPeriodAsync,shot:{t}-hover,esc,menu:GetInvoicesForPeriodAsync,shot:{t}-context-menu,closemenu,filepath:src/Shop.Web/Services/InvoiceService.cs,symbols,fullfile,definition:Invoice@3,shot:{t}-source-view-not-in-change,source:src/Shop.Web/Data/Migrations/20260301120000_InitialCreate.cs,symbols,definition:InitialCreate,shot:{t}-definition-picker,esc,symbolsloading,shot:{t}-symbols-loading'
structure='filepath:src/Shop.Web/Data/Entities/Order.cs,symbols,fullfile,refs:Order,shot:{t}-find-references,refsfilter:out,shot:{t}-find-references-outside-filter,refsfilter:all,refsstreaming:Order,shot:{t}-find-references-streaming,closerefs,filepath:src/Shop.Web/Pages/Orders/Checkout.cshtml.cs,symbols,fullfile,impl:IPaymentGateway,shot:{t}-go-to-implementation,closerefs,filepath:src/Shop.Web/Services/OrderService.cs,symbols,fullfile,callers:GetOrderAsync,shot:{t}-callers,closerefs,filepath:src/Shop.Web/Services/InvoiceService.cs,symbols,changes,lenses,shot:{t}-member-lenses,fullfile,caret:GetInvoicesForPeriodAsync,outline,shot:{t}-file-outline,esc,symbol:GIFP,shot:{t}-go-to-symbol,closepalette'
markup='filepath:src/Shop.Web/Pages/Orders/Edit.cshtml,symbols,fullfile,ctrlhover:_OrderLines,shot:{t}-razor-links,caret:Number,shot:{t}-razor-csharp,hover:_OrderLines,shot:{t}-hover-link,esc,filepath:src/Shop.Web/Pages/Orders/Edit.cshtml.cs,symbols,fullfile,refs:OnPostSaveAsync,shot:{t}-handler-usages-from-markup,closerefs,filepath:src/Shop.Web/wwwroot/js/pages/orders-edit.js,symbols,fullfile,ctrlhover:handler,shot:{t}-script-navigation,filepath:src/Shop.Web/wwwroot/css/site.css,symbols,fullfile,ctrlhover:order@2,shot:{t}-style-links,filepath:src/Shop.Web/Services/CartService.cs,symbols,changes,unfold,basehover:22:15,shot:{t}-base-side-hover,esc,baserefs:22:15,shot:{t}-base-side-references,closerefs,basedef:22:15,shot:{t}-base-side-navigation'

run() { # theme size script
  local script="${3//\{t\}/$1-${2%%x*}}"
  dotnet run --no-build --project "$here/src/Lumen.App" -- --local-repo "$repo@feature/ai-change..main" --capture "$out" \
    --capture-script "$1,size:$2,$script"
}

for theme in dark light; do
  for chunk in "$reading" "$navigation" "$structure" "$markup"; do
    run "$theme" 1280x800 "$chunk"
  done
done
run dark 1920x1080 'rightpane:on,filepath:src/Shop.Web/Data/Entities/Order.cs,symbols,fullfile,refs:Order,shot:{t}-find-references-right-pane'
echo "$out"
