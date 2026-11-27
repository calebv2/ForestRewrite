param([string]$PlanPath=(Join-Path $PSScriptRoot 'Defaults/forest-rewrite-plan.json'))
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'Boundary.cs')
function Assert-That($Condition,$Message) { if(!$Condition){throw $Message} }
function Make-Boundary($Pairs) { $points=@($Pairs | ForEach-Object { [ForestRewrite.Point]::new($_[0],0,$_[1]) }); return [ForestRewrite.Boundary]::new([ForestRewrite.Point[]]$points) }
$square=Make-Boundary @(@(0,0),@(10,0),@(10,10),@(0,10))
Assert-That ($square.Contains(5,5) -and !$square.Contains(11,5)) 'Square containment failed.'
Assert-That ($square.Contains(0,5)) 'Boundary edge failed.'
Assert-That (!$square.Allows(1,5,2) -and $square.Allows(5,5,2)) 'Inset failed.'
Assert-That ($square.IntersectsRect(9,4,12,6) -and !$square.IntersectsRect(11,4,12,6)) 'Chunk intersection failed.'
$concave=Make-Boundary @(@(0,0),@(10,0),@(10,3),@(3,3),@(3,10),@(0,10))
Assert-That (!$concave.Contains(5,5) -and $concave.Contains(1,5)) 'Concave notch failed.'
Assert-That (!$concave.IntersectsRect(4,4,8,8)) 'Chunk in excluded notch failed.'
$rejected=$false
try { $null=Make-Boundary @(@(0,0),@(10,10),@(0,10),@(10,0)) } catch { $rejected=$true }
Assert-That $rejected 'Crossed outline was accepted.'
$plan=Get-Content -LiteralPath $PlanPath -Raw | ConvertFrom-Json
$original=[ForestRewrite.Boundary]::new([ForestRewrite.Point[]]@($plan.boundary | ForEach-Object {[ForestRewrite.Point]::new($_.x,$_.y,$_.z)}))
# Actual assembled terrain is at -2048,-2048 with 4096m sides; allow two 1m cells at the edge.
$clipped=$original.Clip(-2046,-2046,2046,2046)
Assert-That ($clipped.Area -le $original.Area) 'Clipping expanded the polygon.'
foreach($p in $clipped.Points){Assert-That ($p.x -ge -2046 -and $p.x -le 2046 -and $p.z -ge -2046 -and $p.z -le 2046) 'Clipped point outside terrain.'}
$samples=0
for($x=-2100;$x -le 2100;$x+=25){for($z=-2150;$z -le 2250;$z+=25){$expected=$original.Contains($x,$z) -and $x -ge -2046 -and $x -le 2046 -and $z -ge -2046 -and $z -le 2046;Assert-That ($clipped.Contains($x,$z) -eq $expected) "Clip changed interior at $x,$z";$samples++}}
$output=Join-Path (Split-Path $PSScriptRoot -Parent) 'build/plan-check'
New-Item -ItemType Directory -Path $output -Force | Out-Null
@{status='Clipped authoring preview; runtime samples border heights from native terrain';boundary=@($clipped.Points);protectedAreas=@()} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $output 'terrain-clipped-plan.json')
$report=@("Geometry checks passed.","Requested area km2: $($original.Area/1000000)","Clipped area km2: $($clipped.Area/1000000)","Clipped vertices: $($clipped.Points.Count)","Intersection samples checked: $samples","Original authored plan was not modified.","These checks do not validate Unity runtime behavior or performance.")
$report | Set-Content (Join-Path $output 'geometry-check.txt')
$report
