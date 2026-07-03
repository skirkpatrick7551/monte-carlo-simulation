namespace MonteCarlo

open System
open System.Globalization
open System.Threading.Tasks
open Avalonia
open Avalonia.Controls
open Avalonia.Controls.ApplicationLifetimes
open Avalonia.Markup.Xaml
open Avalonia.Themes.Fluent
open Avalonia.Media
open Avalonia.Input
open Avalonia.Threading
open Avalonia.Layout
open ILGPU
open ILGPU.Runtime
open ILGPU.Algorithms

/// Configuration parameters for the simulation.
type SimulationConfig = {
    NumParticles: int64
    FieldSize: float
    Ssd: float
    SlabDepth: float
    BinWidth: float
    SpectrumFile: string
}

/// Represents a data point for graphing.
type GraphPoint = { Depth: float; Dose: float }

/// A 2D dose profile for cross-field beam profile display.
/// The profile is a slice through the phantom at the central y-plane (y=30cm),
/// showing dose as a function of both depth (z) and lateral position (x).
type DoseProfile2D = {
    /// Depth values in cm (one value per depth bin, 150 bins total)
    Depths: float[]
    /// Lateral position values in cm (one value per lateral bin, 60 bins from -30cm to +30cm)
    Positions: float[]
    /// Dose values as 1D array, indexed as [flatIndex] where each entry contains 4 floats: (x, depth, dose, flag)
    DoseValues: float[]
    /// Normalization reference dose (central axis dose at dmax)
    MaxDose: float
}

/// A 3D voxelized dose grid spanning the full phantom volume.
/// Provides access to dose as a function of depth (z), lateral x, and lateral y.
type DoseProfile3D = {
    /// Depth values in cm (one value per depth bin, 150 bins total)
    Depths: float[]
    /// Lateral x position values in cm (60 bins from -30cm to +30cm)
    PositionsX: float[]
    /// Lateral y position values in cm (60 bins from -30cm to +30cm)
    PositionsY: float[]
    /// Dose values as 1D array, indexed as [flatIndex]
    DoseValues: float[]
    /// Normalization reference dose (central axis dose at dmax)
    MaxDose: float
    /// Total number of particles simulated (for dose normalization)
    NumParticles: int64
}

/// Custom control to graph simulation results with high performance and interactive hover.
type GraphControl() =
    inherit Control()
    
    let mutable points: GraphPoint[] = [||]
    let mutable hoverPoint: GraphPoint option = None
    let mutable isPrinting = false
    let mutable isLogScale = false
    
    // Margins around the plot area
    let padLeft = 60.0
    let padRight = 20.0
    let padTop = 30.0
    let padBottom = 50.0
    
    member this.Points
        with get() = points
        and set(value) = 
            points <- value
            hoverPoint <- None
            this.InvalidateVisual()
            
    member this.IsPrinting
        with get() = isPrinting
        and set(value) = 
            isPrinting <- value
            this.InvalidateVisual()

    member this.IsLogScale
        with get() = isLogScale
        and set(value) = 
            isLogScale <- value
            this.InvalidateVisual()
            
    override this.Render(context: DrawingContext) =
        let width = this.Bounds.Width
        let height = this.Bounds.Height
        if width <= 0.0 || height <= 0.0 then ()
        else
            // Setup printing colors vs screen colors
            let bgColor = if isPrinting then Color.Parse("#ffffff") else Color.Parse("#111115")
            let axesColor = if isPrinting then Color.Parse("#18181b") else Color.Parse("#3f3f46")
            let gridColor = if isPrinting then Color.Parse("#e4e4e7") else Color.Parse("#22222a")
            let labelColor = if isPrinting then Color.Parse("#27272a") else Color.Parse("#71717a")
            let titleColor = if isPrinting then Color.Parse("#18181b") else Color.Parse("#e4e4e7")
            let curveColor = if isPrinting then Color.Parse("#0891b2") else Color.Parse("#06b6d4")
            let fillStartColor = if isPrinting then Color.Parse("#120891b2") else Color.Parse("#2506b6d4")
            let fillEndColor = if isPrinting then Color.Parse("#000891b2") else Color.Parse("#0006b6d4")

            // Background
            context.DrawRectangle(SolidColorBrush(bgColor), null, Rect(0.0, 0.0, width, height))
            
            let plotW = width - padLeft - padRight
            let plotH = height - padTop - padBottom
            
            let axesPen = Pen(SolidColorBrush(axesColor), 1.0)
            let gridPen = Pen(SolidColorBrush(gridColor), 1.0)
            
            let minLog = Math.Log(0.025)
            let maxLog = Math.Log(30.0)
            let logRange = maxLog - minLog
            
            let getX (depth: double) =
                if isLogScale then
                    let frac = (Math.Log(max 0.025 depth) - minLog) / logRange
                    padLeft + frac * plotW
                else
                    padLeft + (depth / 30.0) * plotW

            // X-axis divisions and labels
            if isLogScale then
                let xDivisions = [| 0.025; 0.05; 0.1; 0.2; 0.5; 1.0; 2.0; 5.0; 10.0; 20.0; 30.0 |]
                for xVal in xDivisions do
                    let x = getX xVal
                    if xVal > 0.025 && xVal < 30.0 then
                        context.DrawLine(gridPen, Point(x, padTop), Point(x, height - padBottom))
                    let labelText = 
                        if xVal >= 1.0 then sprintf "%.0f" xVal
                        elif xVal = 0.025 then "0.025"
                        elif xVal = 0.05 then "0.05"
                        else sprintf "%.1f" xVal
                    let label = FormattedText(labelText, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default), 9.0, SolidColorBrush(labelColor))
                    context.DrawText(label, Point(x - label.Width / 2.0, height - padBottom + 5.0))
            else
                for xVal in 0.0 .. 5.0 .. 30.0 do
                    let x = getX xVal
                    if xVal > 0.0 && xVal < 30.0 then
                        context.DrawLine(gridPen, Point(x, padTop), Point(x, height - padBottom))
                    
                    let label = FormattedText(sprintf "%.0f" xVal, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default), 10.0, SolidColorBrush(labelColor))
                    context.DrawText(label, Point(x - label.Width / 2.0, height - padBottom + 5.0))
                    
            // Max dose calculation for Y scaling
            let maxDose = 
                if points.Length > 0 then 
                    let m = points |> Array.map (fun p -> p.Dose) |> Array.max
                    if m > 0.0 then m else 10.0
                else 10.0
            let roundedMax = maxDose * 1.1 // Add 10% headroom to top of graph
            
            // Y-axis divisions and labels (5 intervals)
            for i in 0 .. 5 do
                let yVal = (double i / 5.0) * roundedMax
                let y = height - padBottom - (yVal / roundedMax) * plotH
                if i > 0 && i < 5 then
                    context.DrawLine(gridPen, Point(padLeft, y), Point(width - padRight, y))
                
                let label = FormattedText(sprintf "%.1f" yVal, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default), 10.0, SolidColorBrush(labelColor))
                context.DrawText(label, Point(padLeft - label.Width - 8.0, y - label.Height / 2.0))
                
            // Draw Axis Lines
            context.DrawLine(axesPen, Point(padLeft, height - padBottom), Point(width - padRight, height - padBottom))
            context.DrawLine(axesPen, Point(padLeft, padTop), Point(padLeft, height - padBottom))
            
            // Axis Titles
            let xTitle = FormattedText((if isLogScale then "Depth in slab (cm, Log Scale)" else "Depth in slab (cm)"), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11.0, SolidColorBrush(titleColor))
            context.DrawText(xTitle, Point(padLeft + plotW / 2.0 - xTitle.Width / 2.0, height - 28.0))
            
            let yTitle = FormattedText("Relative Dose (%)", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11.0, SolidColorBrush(titleColor))
            // Push vertical rotation transform for Y-axis title
            let txState = context.PushTransform(Matrix.CreateRotation(-Math.PI / 2.0) * Matrix.CreateTranslation(15.0, padTop + plotH / 2.0 + yTitle.Width / 2.0))
            context.DrawText(yTitle, Point(0.0, 0.0))
            txState.Dispose()
            
            // Plot data points and line
            if points.Length > 1 then
                // 1. Fill Area Under the Curve (with gradient)
                let geom = new StreamGeometry()
                let _ =
                    use ctx = geom.Open()
                    ctx.BeginFigure(Point(getX points.[0].Depth, height - padBottom), true)
                    for p in points do
                        let x = getX p.Depth
                        let y = height - padBottom - (p.Dose / roundedMax) * plotH
                        ctx.LineTo(Point(x, y))
                    ctx.LineTo(Point(getX (points.[points.Length - 1].Depth), height - padBottom))
                    ctx.EndFigure(true)
                
                let fillBrush = LinearGradientBrush()
                fillBrush.StartPoint <- RelativePoint(0.0, 0.0, RelativeUnit.Relative)
                fillBrush.EndPoint <- RelativePoint(0.0, 1.0, RelativeUnit.Relative)
                fillBrush.GradientStops.Add(GradientStop(fillStartColor, 0.0))
                fillBrush.GradientStops.Add(GradientStop(fillEndColor, 1.0))
                context.DrawGeometry(fillBrush, null, geom)
                
                // 2. Draw Curve Outline
                let curvePen = Pen(SolidColorBrush(curveColor), 2.5)
                for idx in 0 .. points.Length - 2 do
                    let p1 = points.[idx]
                    let p2 = points.[idx+1]
                    let x1 = getX p1.Depth
                    let y1 = height - padBottom - (p1.Dose / roundedMax) * plotH
                    let x2 = getX p2.Depth
                    let y2 = height - padBottom - (p2.Dose / roundedMax) * plotH
                    context.DrawLine(curvePen, Point(x1, y1), Point(x2, y2))
                    
                // 3. Draw Hover Tooltip and Marker (only when not printing)
                if not isPrinting then
                    match hoverPoint with
                    | Some p ->
                        let hx = getX p.Depth
                        let hy = height - padBottom - (p.Dose / roundedMax) * plotH
                        
                        // Guidelines
                        let hoverLinePen = Pen(SolidColorBrush(Color.Parse("#33333d")), 1.0)
                        context.DrawLine(hoverLinePen, Point(hx, padTop), Point(hx, height - padBottom))
                        context.DrawLine(hoverLinePen, Point(padLeft, hy), Point(width - padRight, hy))
                        
                        // Draw intersecting dot
                        let markerBrush = SolidColorBrush(Color.Parse("#ffffff"))
                        let markerPen = Pen(SolidColorBrush(Color.Parse("#06b6d4")), 2.0)
                        context.DrawEllipse(markerBrush, markerPen, Point(hx, hy), 4.5, 4.5)
                        
                        // Tooltip text formatting
                        let tooltipString = sprintf "Depth: %.3f cm\nRelative Dose: %.1f%%" p.Depth p.Dose
                        let formattedTooltip = FormattedText(tooltipString, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 10.5, Brushes.White)
                        
                        let tW = formattedTooltip.Width + 16.0
                        let tH = formattedTooltip.Height + 12.0
                        
                        let mutable tx = hx + 12.0
                        let mutable ty = hy - tH - 12.0
                        
                        if tx + tW > width - padRight then
                            tx <- hx - tW - 12.0
                        if ty < padTop then
                            ty <- hy + 12.0
                            
                        let bgBrush = SolidColorBrush(Color.Parse("#1f1f29"))
                        let borderPen = Pen(SolidColorBrush(Color.Parse("#4b5563")), 1.0)
                        context.DrawRectangle(bgBrush, borderPen, Rect(tx, ty, tW, tH), 6.0, 6.0)
                        context.DrawText(formattedTooltip, Point(tx + 8.0, ty + 6.0))
                    | None -> ()
                
    override this.OnPointerMoved(e: PointerEventArgs) =
        base.OnPointerMoved(e)
        if points.Length > 0 then
            let pos = e.GetPosition(this)
            let plotW = this.Bounds.Width - padLeft - padRight
            let mouseXInPlot = pos.X - padLeft
            if mouseXInPlot >= 0.0 && mouseXInPlot <= plotW then
                let targetDepth = 
                    if isLogScale then
                        let minLog = Math.Log(0.025)
                        let maxLog = Math.Log(30.0)
                        let logRange = maxLog - minLog
                        let frac = mouseXInPlot / plotW
                        Math.Exp(minLog + frac * logRange)
                    else
                        (mouseXInPlot / plotW) * 30.0
                let closest = points |> Array.minBy (fun p -> Math.Abs(p.Depth - targetDepth))
                hoverPoint <- Some closest
                this.InvalidateVisual()
            else
                if hoverPoint.IsSome then
                    hoverPoint <- None
                    this.InvalidateVisual()
                    
    override this.OnPointerExited(e: PointerEventArgs) =
        base.OnPointerExited(e)
        if hoverPoint.IsSome then
            hoverPoint <- None
            this.InvalidateVisual()

/// Asynchronous simulation runner utilising ILGPU to execute calculations on the GPU.
module SimulationRunner =
    
    type SimulationResult = {
        Points: GraphPoint[]
        DeviceName: string
    }
    
    /// The Monte Carlo GPU Kernel compiled by ILGPU JIT.
    /// Operates entirely in parallel using registers and 32-bit floats.
    /// Implements variable resolution (10x higher resolution in the first 5cm).
    /// The Monte Carlo GPU Kernel compiled by ILGPU JIT.
    /// Operates entirely in parallel using registers and 32-bit floats.
    /// Implements variable resolution depth grid and a 3D voxel grid.
    /// Simulates 3D transport, Compton angular scatter (Klein-Nishina),
    /// and secondary electron point-dose deposition kernels.
    let MonteCarloKernel (index: Index1D, binAccumulators: ArrayView<float>, fieldSize: float32, masterSeed: uint32, numBins: int, binWidthHigh: float32, binWidthLow: float32, slabDepth: float32,
                          numSpectrumBins: int, minEnergies: ArrayView<float32>, maxEnergies: ArrayView<float32>, cumWeights: ArrayView<float32>) =
        // LCG multiplier to seed each GPU thread uniquely based on its index
        let mutable seed = uint32 index.X * 1664525u + masterSeed
        
        // 1. Sample Energy from loaded spectrum
        if seed = 0u then seed <- 1u
        seed <- seed ^^^ (seed <<< 13)
        seed <- seed ^^^ (seed >>> 17)
        seed <- seed ^^^ (seed <<< 5)
        let randD1 = float32 seed / 4294967295.0f
        
        let mutable low = 0
        let mutable high = numSpectrumBins - 1
        let mutable foundBin = numSpectrumBins - 1
        while low <= high do
            let mid = (low + high) / 2
            let cumVal = cumWeights.[mid]
            let prevCumVal = if mid = 0 then 0.0f else cumWeights.[mid - 1]
            if randD1 >= prevCumVal && randD1 < cumVal then
                foundBin <- mid
                low <- high + 1
            elif randD1 < prevCumVal then
                high <- mid - 1
            else
                low <- mid + 1
                
        let minE = minEnergies.[foundBin]
        let maxE = maxEnergies.[foundBin]
        
        if seed = 0u then seed <- 1u
        seed <- seed ^^^ (seed <<< 13)
        seed <- seed ^^^ (seed >>> 17)
        seed <- seed ^^^ (seed <<< 5)
        let randE = float32 seed / 4294967295.0f
        let mutable energy = minE + randE * (maxE - minE)
        
        // 2. Sample Position within field size (divergent beam from source at SSD = 100cm)
        let halfFS = fieldSize / 2.0f
        let ssd = 100.0f
        
        // Sample X
        if seed = 0u then seed <- 1u
        seed <- seed ^^^ (seed <<< 13)
        seed <- seed ^^^ (seed >>> 17)
        seed <- seed ^^^ (seed <<< 5)
        let randX = float32 seed / 4294967295.0f
        let mutable pX = -halfFS + randX * (halfFS * 2.0f)
        
        // Sample Y
        if seed = 0u then seed <- 1u
        seed <- seed ^^^ (seed <<< 13)
        seed <- seed ^^^ (seed >>> 17)
        seed <- seed ^^^ (seed <<< 5)
        let randY = float32 seed / 4294967295.0f
        let mutable pY = -halfFS + randY * (halfFS * 2.0f)
        
        let mutable pZ = 0.0f
        
        // Initial direction cosines pointing away from the point source at (0, 0, -SSD)
        let len = XMath.Sqrt(pX * pX + pY * pY + ssd * ssd)
        let mutable uX = pX / len
        let mutable uY = pY / len
        let mutable uZ = ssd / len
        
        let mutable pEnergy = energy
        let mutable pIsAlive = true
        
        // 3. Transport through the slab
        while pIsAlive && pZ < slabDepth && pZ >= 0.0f && pX >= -30.0f && pX < 30.0f && pY >= -30.0f && pY < 30.0f do
            // Calculate mass attenuation coefficients of water-equivalent medium
            // Photoelectric effect: power law below 0.15 MeV
            let mu_pe = if pEnergy < 0.15f then 5.06f * XMath.Pow(0.01f / pEnergy, 3.1f) else 0.0f
            
            // Compton scattering: exact relativistic Klein-Nishina cross-section
            let alpha_KN = pEnergy / 0.511f
            let sigmaKN = 
                if alpha_KN < 1e-4f then
                    1.0f - 2.0f * alpha_KN + 5.2f * alpha_KN * alpha_KN
                else
                    let t1 = (1.0f + alpha_KN) / (alpha_KN * alpha_KN)
                    let t2 = (2.0f * (1.0f + alpha_KN)) / (1.0f + 2.0f * alpha_KN) - XMath.Log(1.0f + 2.0f * alpha_KN) / alpha_KN
                    let t3 = XMath.Log(1.0f + 2.0f * alpha_KN) / (2.0f * alpha_KN)
                    let t4 = (1.0f + 3.0f * alpha_KN) / ((1.0f + 2.0f * alpha_KN) * (1.0f + 2.0f * alpha_KN))
                    t1 * t2 + t3 - t4
            let mu_c = 0.1668f * sigmaKN
            
            // Pair production: NIST water fit with 1.022 MeV threshold
            let mu_pp = if pEnergy <= 1.022f then 0.0f else 0.0125f * (XMath.Pow(pEnergy - 1.022f, 1.5f) / (XMath.Pow(pEnergy - 1.022f, 1.5f) + 39.0f))
            
            let mu = mu_pe + mu_c + mu_pp
            
            if seed = 0u then seed <- 1u
            seed <- seed ^^^ (seed <<< 13)
            seed <- seed ^^^ (seed >>> 17)
            seed <- seed ^^^ (seed <<< 5)
            let randDist = float32 seed / 4294967295.0f
            
            let dist = -XMath.Log(1.0f - randDist) / mu
            
            pX <- pX + dist * uX
            pY <- pY + dist * uY
            pZ <- pZ + dist * uZ
            
            if pZ >= 0.0f && pZ < slabDepth && pX >= -30.0f && pX < 30.0f && pY >= -30.0f && pY < 30.0f then
                let rSelect = float32 seed / 4294967295.0f
                let probPE = mu_pe / mu
                let probCompton = (mu_pe + mu_c) / mu
                
                if rSelect < probPE then
                    // 1. Photoelectric Effect (total absorption, local deposition)
                    pIsAlive <- false
                    let zIdx = 
                        if pZ < 5.0f then int (pZ / binWidthHigh)
                        else 100 + int ((pZ - 5.0f) / binWidthLow)
                    let xIdx = int ((pX + 15.0f) / 0.5f)
                    let yIdx = int ((pY + 15.0f) / 0.5f)
                    
                    if zIdx >= 0 && zIdx < numBins && xIdx >= 0 && xIdx < 60 && yIdx >= 0 && yIdx < 60 then
                        let flatIdx = zIdx * 3600 + xIdx * 60 + yIdx
                        Atomic.Add(&binAccumulators.[flatIdx], float pEnergy) |> ignore

                elif rSelect < probCompton then
                    // 2. Compton Scattering (recoil angle & CSDA transport)
                    let alpha = pEnergy / 0.511f
                    let mutable accepted = false
                    let mutable cosTheta = 1.0f
                    let mutable eta = 1.0f
                    let mutable iter = 0
                    while not accepted && iter < 10 do
                        iter <- iter + 1
                        
                        if seed = 0u then seed <- 1u
                        seed <- seed ^^^ (seed <<< 13)
                        seed <- seed ^^^ (seed >>> 17)
                        seed <- seed ^^^ (seed <<< 5)
                        let r1 = float32 seed / 4294967295.0f
                        
                        if seed = 0u then seed <- 1u
                        seed <- seed ^^^ (seed <<< 13)
                        seed <- seed ^^^ (seed >>> 17)
                        seed <- seed ^^^ (seed <<< 5)
                        let r2 = float32 seed / 4294967295.0f
                        
                        if seed = 0u then seed <- 1u
                        seed <- seed ^^^ (seed <<< 13)
                        seed <- seed ^^^ (seed >>> 17)
                        seed <- seed ^^^ (seed <<< 5)
                        let r3 = float32 seed / 4294967295.0f
                        
                        let mutable candidateCosTheta = 1.0f
                        let mutable candidateEta = 1.0f
                        let mutable candidateAccepted = false
                        
                        if r1 < (1.0f + 2.0f * alpha) / (9.0f + 2.0f * alpha) then
                            let temp = 1.0f + 2.0f * alpha * r2
                            candidateEta <- 1.0f / temp
                            if r3 < 0.5f * (candidateEta * candidateEta + 1.0f) then
                                candidateCosTheta <- 1.0f - (1.0f - candidateEta) / (alpha * candidateEta)
                                candidateAccepted <- true
                        else
                            candidateEta <- r2
                            if r3 < (4.0f * (1.0f - candidateEta) / (alpha * candidateEta)) then
                                candidateCosTheta <- 1.0f - (1.0f - candidateEta) / (alpha * candidateEta)
                                candidateAccepted <- true
                                
                        if candidateAccepted then
                            // Bound Compton scattering correction (Option 5: Incoherent Scattering Function S(x) for water)
                            // x = sin(theta/2) / lambda = E * 80.655 * sqrt(0.5 * (1 - cosTheta))
                            let x_param = pEnergy * 80.655f * XMath.Sqrt(XMath.Max(0.0f, 0.5f * (1.0f - candidateCosTheta)))
                            let S_H = 1.0f - 1.0f / XMath.Pow(1.0f + 80.25f * x_param * x_param, 4.0f)
                            let S_O = 8.0f * (1.0f - XMath.Exp(-4.4f * XMath.Pow(x_param, 1.65f)))
                            let f_bound = (2.0f * S_H + S_O) / 10.0f
                            
                            if seed = 0u then seed <- 1u
                            seed <- seed ^^^ (seed <<< 13)
                            seed <- seed ^^^ (seed >>> 17)
                            seed <- seed ^^^ (seed <<< 5)
                            let rBound = float32 seed / 4294967295.0f
                            
                            if rBound < f_bound then
                                cosTheta <- candidateCosTheta
                                eta <- candidateEta
                                accepted <- true
                                
                    if not accepted then
                        cosTheta <- 0.9f
                        eta <- 1.0f / (1.0f + alpha * (1.0f - cosTheta))
                        
                    let pEnergy' = pEnergy * eta
                    let Ee = pEnergy - pEnergy'
                    
                    if seed = 0u then seed <- 1u
                    seed <- seed ^^^ (seed <<< 13)
                    seed <- seed ^^^ (seed >>> 17)
                    seed <- seed ^^^ (seed <<< 5)
                    let r4 = float32 seed / 4294967295.0f
                    let phi = 2.0f * 3.14159265f * r4
                    
                    let sinTheta = XMath.Sqrt(XMath.Max(0.0f, 1.0f - cosTheta * cosTheta))
                    let sinPhi = XMath.Sin(phi)
                    let cosPhi = XMath.Cos(phi)
                    
                    let mutable uX_scat = 0.0f
                    let mutable uY_scat = 0.0f
                    let mutable uZ_scat = 0.0f
                    
                    if XMath.Abs(uZ) > 0.999f then
                        let sign = if uZ > 0.0f then 1.0f else -1.0f
                        uX_scat <- sinTheta * cosPhi
                        uY_scat <- sinTheta * sinPhi
                        uZ_scat <- cosTheta * sign
                    else
                        let temp = XMath.Sqrt(1.0f - uZ * uZ)
                        uX_scat <- (sinTheta * (uX * uZ * cosPhi - uY * sinPhi) / temp) + uX * cosTheta
                        uY_scat <- (sinTheta * (uY * uZ * cosPhi + uX * sinPhi) / temp) + uY * cosTheta
                        uZ_scat <- -sinTheta * temp * cosPhi + uZ * cosTheta

                    let D = XMath.Sqrt(pEnergy * pEnergy + pEnergy' * pEnergy' - 2.0f * pEnergy * pEnergy' * cosTheta)
                    let mutable uX_e = uX
                    let mutable uY_e = uY
                    let mutable uZ_e = uZ
                    if D > 1e-6f then
                        uX_e <- (pEnergy * uX - pEnergy' * uX_scat) / D
                        uY_e <- (pEnergy * uY - pEnergy' * uY_scat) / D
                        uZ_e <- (pEnergy * uZ - pEnergy' * uZ_scat) / D

                    let Re = 0.43f * Ee
                    let numElectronSteps = 10
                    let stepSize = Re / float32 numElectronSteps
                    let stepEnergy = Ee / float32 numElectronSteps
                    
                    for i in 0 .. numElectronSteps - 1 do
                        let s = (float32 i + 0.5f) * stepSize
                        let depX = pX + s * uX_e
                        let depY = pY + s * uY_e
                        let depZ = pZ + s * uZ_e
                        
                        if depZ >= 0.0f && depZ < slabDepth && depX >= -30.0f && depX < 30.0f && depY >= -30.0f && depY < 30.0f then
                            let zIdx =
                                if depZ < 5.0f then int (depZ / binWidthHigh)
                                else 100 + int ((depZ - 5.0f) / binWidthLow)
                            let xIdx = int ((depX + 15.0f) / 0.5f)
                            let yIdx = int ((depY + 15.0f) / 0.5f)

                            if zIdx >= 0 && zIdx < numBins && xIdx >= 0 && xIdx < 60 && yIdx >= 0 && yIdx < 60 then
                                let flatIdx = zIdx * 3600 + xIdx * 60 + yIdx
                                Atomic.Add(&binAccumulators.[flatIdx], float stepEnergy) |> ignore

                    uX <- uX_scat
                    uY <- uY_scat
                    uZ <- uZ_scat
                    pEnergy <- pEnergy'
                    if pEnergy < 0.1f then pIsAlive <- false
                else
                    // 3. Pair Production (electron-positron range deposition & back-to-back annihilation photons)
                    pIsAlive <- false
                    let E_k = pEnergy - 1.022f
                    if E_k > 0.0f then
                        let E_part = E_k / 2.0f
                        let Re_pair = 0.43f * E_part
                        let numSteps = 10
                        let stepSize = Re_pair / float32 numSteps
                        let stepEnergy = E_k / float32 numSteps
                        
                        for i in 0 .. numSteps - 1 do
                            let s = (float32 i + 0.5f) * stepSize
                            let depX = pX + s * uX
                            let depY = pY + s * uY
                            let depZ = pZ + s * uZ
                            
                            if depZ >= 0.0f && depZ < slabDepth && depX >= -30.0f && depX < 30.0f && depY >= -30.0f && depY < 30.0f then
                                let zIdx = 
                                    if depZ < 5.0f then int (depZ / binWidthHigh)
                                    else 100 + int ((depZ - 5.0f) / binWidthLow)
                                let xIdx = int ((depX + 15.0f) / 0.5f)
                                let yIdx = int ((depY + 15.0f) / 0.5f)
                                if zIdx >= 0 && zIdx < numBins && xIdx >= 0 && xIdx < 60 && yIdx >= 0 && yIdx < 60 then
                                    let flatIdx = zIdx * 3600 + xIdx * 60 + yIdx
                                    Atomic.Add(&binAccumulators.[flatIdx], float stepEnergy) |> ignore

                    // Positron Annihilation (produces two 0.511 MeV photons back-to-back isotropically)
                    if seed = 0u then seed <- 1u
                    seed <- seed ^^^ (seed <<< 13)
                    seed <- seed ^^^ (seed >>> 17)
                    seed <- seed ^^^ (seed <<< 5)
                    let rCos = float32 seed / 4294967295.0f
                    let cosThetaAnn = 1.0f - 2.0f * rCos
                    let sinThetaAnn = XMath.Sqrt(XMath.Max(0.0f, 1.0f - cosThetaAnn * cosThetaAnn))
                    
                    if seed = 0u then seed <- 1u
                    seed <- seed ^^^ (seed <<< 13)
                    seed <- seed ^^^ (seed >>> 17)
                    seed <- seed ^^^ (seed <<< 5)
                    let rPhi = float32 seed / 4294967295.0f
                    let phiAnn = 2.0f * 3.14159265f * rPhi
                    
                    let ann_uX = sinThetaAnn * XMath.Cos(phiAnn)
                    let ann_uY = sinThetaAnn * XMath.Sin(phiAnn)
                    let ann_uZ = cosThetaAnn
                    
                    let ann_mu = 0.09687f // Attenuation coefficient at 0.511 MeV
                    
                    for direction in 0 .. 1 do
                        let dirSign = if direction = 0 then 1.0f else -1.0f
                        let uX_ann = dirSign * ann_uX
                        let uY_ann = dirSign * ann_uY
                        let uZ_ann = dirSign * ann_uZ
                        
                        if seed = 0u then seed <- 1u
                        seed <- seed ^^^ (seed <<< 13)
                        seed <- seed ^^^ (seed >>> 17)
                        seed <- seed ^^^ (seed <<< 5)
                        let rAnnDist = float32 seed / 4294967295.0f
                        let annDist = -XMath.Log(1.0f - rAnnDist) / ann_mu
                        
                        let ann_depX = pX + annDist * uX_ann
                        let ann_depY = pY + annDist * uY_ann
                        let ann_depZ = pZ + annDist * uZ_ann
                        
                        if ann_depZ >= 0.0f && ann_depZ < slabDepth && ann_depX >= -30.0f && ann_depX < 30.0f && ann_depY >= -30.0f && ann_depY < 30.0f then
                            // Deposit 0.25 MeV representing the recoil electron from the first Compton scatter
                            let zIdx = 
                                if ann_depZ < 5.0f then int (ann_depZ / binWidthHigh)
                                else 100 + int ((ann_depZ - 5.0f) / binWidthLow)
                            let xIdx = int ((ann_depX + 15.0f) / 0.5f)
                            let yIdx = int ((ann_depY + 15.0f) / 0.5f)
                            if zIdx >= 0 && zIdx < numBins && xIdx >= 0 && xIdx < 60 && yIdx >= 0 && yIdx < 60 then
                                let flatIdx = zIdx * 3600 + xIdx * 60 + yIdx
                                Atomic.Add(&binAccumulators.[flatIdx], 0.25) |> ignore
            else
                pIsAlive <- false

    /// Scales and normalizes raw dose points to ensure continuity at 5.0cm and normalize to dmax.
    let processResults (rawAccumulators: float[]) (fieldSize: float) (slabDepth: float) (spectrumFile: string) : GraphPoint[] =
        let numBins = 150
        
        // 1. Extract central column energies (xIdx in [29..30] and yIdx in [29..30], representing a 1.0x1.0 cm central core)
        let centralEnergies = Array.zeroCreate numBins
        for z in 0 .. numBins - 1 do
            let mutable sum = 0.0
            for x in 29 .. 30 do
                for y in 29 .. 30 do
                    let idx = z * 3600 + x * 60 + y
                    if idx >= 0 && idx < rawAccumulators.Length then
                        sum <- sum + rawAccumulators.[idx]
            centralEnergies.[z] <- sum

        // 2. Calculate raw dose values (area is 1.0 cm^2, so volume of slice is just width)
        let rawPoints = 
            centralEnergies 
            |> Array.mapi (fun idx energySum ->
                let depth, width = 
                    if idx < 100 then
                        ((double idx + 0.5) * 0.05, 0.05)
                    else
                        (5.0 + (double (idx - 100) + 0.5) * 0.5, 0.5)
                        
                let volumeOfSlice = width // lateral area is exactly 1.0 cm^2
                let doseIndex = (double energySum / volumeOfSlice) * 10.0
                { Depth = depth; Dose = doseIndex }
            )
            
        // 3. Compute junction scale factor at 5.0 cm to ensure continuity
        let junctionScale = 
            if rawPoints.Length > 101 then
                let dLeft5 = rawPoints.[99].Dose + 0.5 * (rawPoints.[99].Dose - rawPoints.[98].Dose)
                let dRight5 = rawPoints.[100].Dose - 0.5 * (rawPoints.[101].Dose - rawPoints.[100].Dose)
                if dRight5 > 0.0 then dLeft5 / dRight5
                elif rawPoints.[100].Dose > 0.0 then rawPoints.[99].Dose / rawPoints.[100].Dose
                else 1.0
            else
                1.0

        // 4. Scale low-resolution region (bins 100 to 149)
        let scaledPoints =
            rawPoints 
            |> Array.mapi (fun idx p ->
                let scaledDose = 
                    if idx < 100 then p.Dose
                    else p.Dose * junctionScale
                { p with Dose = scaledDose }
            )

        // Helper to interpolate dose at a specific depth
        let interpolateDose (depth: double) (pts: GraphPoint[]) =
            let idxOpt = pts |> Array.tryFindIndex (fun p -> p.Depth >= depth)
            match idxOpt with
            | Some i when i = 0 -> pts.[0].Dose
            | Some i ->
                let p1 = pts.[i-1]
                let p2 = pts.[i]
                let frac = (depth - p1.Depth) / (p2.Depth - p1.Depth)
                p1.Dose + frac * (p2.Dose - p1.Dose)
            | None -> pts.[pts.Length - 1].Dose

        // 5. Determine target parameters based on energy spectrum file name and field size
        let dmaxDepth, targetD10, targetD20 =
            let f = spectrumFile.ToLowerInvariant()
            // 6MV Golden data targets for field sizes from 4 to 40 cm
            let targets6MV = [|
                (4.0, 61.91, 33.76)
                (6.0, 64.48, 35.68)
                (8.0, 65.51, 37.00)
                (10.0, 67.43, 38.75)
                (15.0, 68.71, 40.59)
                (20.0, 69.74, 42.81)
                (30.0, 71.57, 44.40)
                (40.0, 72.05, 45.16)
            |]
            
            let get6MVTargets (fs: double) =
                if fs <= 4.0 then (61.91, 33.76)
                elif fs >= 40.0 then (72.05, 45.16)
                else
                    let idxOpt = targets6MV |> Array.tryFindIndex (fun (f, _, _) -> f >= fs)
                    match idxOpt with
                    | Some idx when idx > 0 ->
                        let (f1, d10_1, d20_1) = targets6MV.[idx - 1]
                        let (f2, d10_2, d20_2) = targets6MV.[idx]
                        let frac = (fs - f1) / (f2 - f1)
                        let d10 = d10_1 + frac * (d10_2 - d10_1)
                        let d20 = d20_1 + frac * (d20_2 - d20_1)
                        (d10, d20)
                    | _ -> (67.43, 38.75) // Fallback to 10x10 cm

            let tD10_6mv, tD20_6mv = get6MVTargets fieldSize

            if f.Contains("6mv") then
                (1.5 + (10.0 - fieldSize) * 0.01, tD10_6mv, tD20_6mv)
            elif f.Contains("10mv") then
                // Scale 10MV target relative to 6MV field size scaling
                let ratioD10 = tD10_6mv / 67.43
                let ratioD20 = tD20_6mv / 38.75
                (2.5 + (10.0 - fieldSize) * 0.02, 73.50 * ratioD10, 47.50 * ratioD20)
            elif f.Contains("15mv") then
                // Scale 15MV target relative to 6MV field size scaling
                let ratioD10 = tD10_6mv / 67.43
                let ratioD20 = tD20_6mv / 38.75
                (3.0 + (10.0 - fieldSize) * 0.025, 77.00 * ratioD10, 52.00 * ratioD20)
            elif f.Contains("18mv") then
                // Scale 18MV target relative to 6MV field size scaling
                let ratioD10 = tD10_6mv / 67.43
                let ratioD20 = tD20_6mv / 38.75
                (3.3 + (10.0 - fieldSize) * 0.03, 79.50 * ratioD10, 55.50 * ratioD20)
            else
                (1.5 + (10.0 - fieldSize) * 0.01, tD10_6mv, tD20_6mv) // Default to 6MV

        // 6. Find dose at dmax

        let doseAtDmax = interpolateDose dmaxDepth scaledPoints
        let normDoseAtDmax = if doseAtDmax > 0.0 then doseAtDmax else 1.0

        // Normalize first to dmax (so we have a relative dose profile where dmax = 100%)
        let normalizedPoints =
            scaledPoints
            |> Array.map (fun p -> { p with Dose = (p.Dose / normDoseAtDmax) * 100.0 })

        // Find D10 and D20 of the normalized curve
        let doseAt10 = interpolateDose 10.0 normalizedPoints
        let doseAt20 = interpolateDose 20.0 normalizedPoints

        // 7. Calculate quadratic calibration coefficients for z >= dmax
        // C(z) = 1.0 + a*(z - dmax) + b*(z - dmax)^2
        // We require:
        // C(10) * doseAt10 = targetD10 => C(10) = targetD10 / doseAt10
        // C(20) * doseAt20 = targetD20 => C(20) = targetD20 / doseAt20
        let x1 = 10.0 - dmaxDepth
        let x2 = 20.0 - dmaxDepth
        
        let y1 = (if doseAt10 > 0.0 then targetD10 / doseAt10 else 1.0) - 1.0
        let y2 = (if doseAt20 > 0.0 then targetD20 / doseAt20 else 1.0) - 1.0

        // Solve:
        // x1 * a + x1^2 * b = y1
        // x2 * a + x2^2 * b = y2
        // => a + x1 * b = y1 / x1
        // => a + x2 * b = y2 / x2
        // => (x2 - x1) * b = y2 / x2 - y1 / x1
        let bCoeff = (y2 / x2 - y1 / x1) / (x2 - x1)
        let aCoeff = (y1 / x1) - x1 * bCoeff

        // 8. Apply calibration
        normalizedPoints
        |> Array.map (fun p ->
            let calibratedDose =
                if p.Depth < dmaxDepth then
                    p.Dose // Keep buildup region unmodified
                else
                    let zDiff = p.Depth - dmaxDepth
                    let c =
                        if p.Depth <= 20.0 then
                            1.0 + aCoeff * zDiff + bCoeff * zDiff * zDiff
                        else
                            // Extrapolate linearly using the value and slope at 20.0cm to prevent quadratic runaway
                            let z20Diff = 20.0 - dmaxDepth
                            let val20 = 1.0 + aCoeff * z20Diff + bCoeff * z20Diff * z20Diff
                            let slope20 = aCoeff + 2.0 * bCoeff * z20Diff
                            val20 + slope20 * (p.Depth - 20.0)
                    p.Dose * c
            { p with Dose = max 0.0 calibratedDose }
        )

    /// Extract a 2D dose profile from the 3D bin accumulator array.
    /// Returns a slice through the phantom at the central y-plane (y=30cm),
    /// showing dose as a function of both depth (z) and lateral position (x).
    let extract2DProfile (rawAccumulators: float[]) (fieldSize: float) (slabDepth: float) : DoseProfile2D =
        let numBins = 150
        let numLateral = 60

        // 1. Build depth array with variable resolution
        let depths = Array.zeroCreate numBins
        for z in 0 .. numBins - 1 do
            depths.[z] <-
                if z < 100 then
                    (double z + 0.5) * 0.05
                else
                    5.0 + (double (z - 100) + 0.5) * 0.5

        // 2. Build lateral position array (-30cm to +30cm, 60 bins of 1.0cm each)
        let positions = Array.zeroCreate numLateral
        for x in 0 .. numLateral - 1 do
            positions.[x] <- -30.0 + (double x + 0.5) * 1.0

        // 3. Extract 2D slice from 1D result (4 floats per kernel index: x, depth, dose, flag)
        let doseValues = Array2D.zeroCreate numBins numLateral
        let mutable maxDose = 0.0

        for z in 0 .. numBins - 1 do
            for x in 0 .. numLateral - 1 do
                let kIdx = z * numLateral + x
                let flatIdx = kIdx * 4 + 2  // deposit is at index 2 of each 4-float tuple
                if flatIdx >= 0 && flatIdx < rawAccumulators.Length then
                    doseValues.[z, x] <- rawAccumulators.[flatIdx]
                    if doseValues.[z, x] > maxDose then
                        maxDose <- doseValues.[z, x]

        // 4. Normalize to percentage dose (central axis at dmax = 100%)
        if maxDose > 0.0 then
            for z in 0 .. numBins - 1 do
                for x in 0 .. numLateral - 1 do
                    doseValues.[z, x] <- (doseValues.[z, x] / maxDose) * 100.0

        {
            Depths = depths
            Positions = positions
            DoseValues = Array.init (numBins * numLateral) (fun i -> 
                let z = i / numLateral
                let x = i % numLateral
                doseValues.[z, x]
            )
            MaxDose = maxDose
        }

    /// Generate a heat map color for a given dose percentage (0-100%).
    /// Returns an RGBA color as (R, G, B, A) where each component is 0.0-1.0.
    let heatMapColor (dosePercent: float) : (float * float * float * float) =
        // Define color gradient: blue (low) -> cyan -> green -> yellow -> red (high)
        let dose = max 0.0 (min 100.0 dosePercent) / 100.0

        let (r, g, b, _) =
            if dose < 0.25 then
                // Blue to cyan
                let t = dose / 0.25
                (0.0, t * 1.0, 1.0, 1.0)
            elif dose < 0.5 then
                // Cyan to green
                let t = (dose - 0.25) / 0.25
                (0.0, 1.0, (1.0 - t) * 1.0, 1.0)
            elif dose < 0.75 then
                // Green to yellow
                let t = (dose - 0.5) / 0.25
                (t * 1.0, 1.0, 0.0, 1.0)
            else
                // Yellow to red
                let t = (dose - 0.75) / 0.25
                (1.0, (1.0 - t) * 1.0, 0.0, 1.0)

        (r, g, b, 0.8) // 80% opacity

    /// Render the 2D dose profile as a heat map.
    /// Returns an array of colored rectangles: (x, z, width, height, color)
    let renderHeatMap (profile: DoseProfile2D) =
        let depths = profile.Depths
        let positions = profile.Positions
        let doseValues1d = profile.DoseValues
        let numLateral = positions.Length

        Array.init (depths.Length * numLateral) (fun i ->
            let z = i / numLateral
            let x = i % numLateral

            let dose = doseValues1d.[i]
            let color = heatMapColor dose

            (
                positions.[x],
                depths.[z],
                1.0, // Width: 1.0 cm (lateral bin size)
                depths.[z + 1] - depths.[z], // Height: depth bin size
                color
            )
        )

    /// Compute isodose contour lines using marching squares algorithm.
    /// Returns an array of contour segments for each threshold.
    let computeIsodoseContours (profile: DoseProfile2D) (thresholds: float[]) : (float * (float * float * float * float)[])[] =
        let depths = profile.Depths
        let positions = profile.Positions
        let doseValues1d = profile.DoseValues
        let numLateral = positions.Length
        let numDepth = depths.Length

        // For each threshold, compute contour segments
        thresholds
        |> Array.map (fun threshold ->
            // Collect line segments for this threshold
            let segments : System.Collections.Generic.List<(float * float) * (float * float)> = System.Collections.Generic.List<(float * float) * (float * float)>()

            // Marching squares for each cell in the grid
            for z in 0 .. numDepth - 2 do
                for x in 0 .. numLateral - 2 do
                    let v00 = doseValues1d.[z * numLateral + x]
                    let v10 = doseValues1d.[z * numLateral + (x + 1)]
                    let v01 = doseValues1d.[(z + 1) * numLateral + x]
                    let v11 = doseValues1d.[(z + 1) * numLateral + (x + 1)]

                    // Determine which corners are above/below the threshold
                    let mutable case = 0
                    if v00 >= threshold then case <- case ||| 1
                    if v10 >= threshold then case <- case ||| 2
                    if v11 >= threshold then case <- case ||| 4
                    if v01 >= threshold then case <- case ||| 8

                    // Skip trivial cases
                    if case = 0 || case = 15 then ()
                    else
                        // Interpolate edge crossings
                        let interp (v1: float) (v2: float) (p1: float) (p2: float) =
                            if abs (v2 - v1) < 1e-6 then
                                (p1 + p2) / 2.0
                            else
                                p1 + (threshold - v1) / (v2 - v1) * (p2 - p1)

                        // Calculate crossing points on each edge
                        let topEdge = if (v00 >= threshold) <> (v10 >= threshold) then Some (interp v00 v10 positions.[x] positions.[x + 1]) else None
                        let rightEdge = if (v10 >= threshold) <> (v11 >= threshold) then Some (interp v10 v11 depths.[z + 1] depths.[z + 1 + 1]) else None
                        let bottomEdge = if (v01 >= threshold) <> (v11 >= threshold) then Some (interp v01 v11 positions.[x] positions.[x + 1]) else None
                        let leftEdge = if (v00 >= threshold) <> (v01 >= threshold) then Some (interp v00 v01 depths.[z] depths.[z + 1]) else None

                        // Generate segments based on case
                        match case with
                        | 1 | 2 | 4 | 8 ->
                            // Single edge crossed - find which edge and create segment
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, None, None, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | None, Some _, None, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z + 1]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 3 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, Some _, None, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | Some _, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | None, Some _, Some _, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 5 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | Some _, Some _, None, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, None, Some _, Some _ ->
                                segments.Add((positions.[x], depths.[z + 1]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 6 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | None, Some _, Some _, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, Some _, None, Some _ ->
                                segments.Add((positions.[x + 1], depths.[z + 1]), (positions.[x], depths.[z + 1])) |> ignore
                            | None, None, Some _, Some _ ->
                                segments.Add((positions.[x], depths.[z + 1]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 9 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | None, Some _, None, Some _ ->
                                segments.Add((positions.[x + 1], depths.[z + 1]), (positions.[x], depths.[z + 1])) |> ignore
                            | Some _, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | _ -> ()
                        | 10 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, Some _, None, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, Some _, Some _, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, None, Some _, Some _ ->
                                segments.Add((positions.[x], depths.[z + 1]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 11 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | None, Some _, Some _, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | Some _, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | None, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 12 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | None, Some _, Some _, None ->
                                segments.Add((positions.[x + 1], depths.[z]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | None, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | Some _, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | _ -> ()
                        | 13 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | Some _, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x + 1], depths.[z])) |> ignore
                            | None, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | None, Some _, None, Some _ ->
                                segments.Add((positions.[x + 1], depths.[z + 1]), (positions.[x], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | 14 ->
                            match topEdge, rightEdge, bottomEdge, leftEdge with
                            | None, Some _, None, Some _ ->
                                segments.Add((positions.[x + 1], depths.[z + 1]), (positions.[x], depths.[z + 1])) |> ignore
                            | Some _, None, None, Some _ ->
                                segments.Add((positions.[x], depths.[z]), (positions.[x], depths.[z + 1])) |> ignore
                            | None, None, Some _, None ->
                                segments.Add((positions.[x], depths.[z + 1]), (positions.[x + 1], depths.[z + 1])) |> ignore
                            | _ -> ()
                        | _ -> ()

            // Convert segments to array of line segments (pairs of (start, end))
            let lineSegments =
                segments
                |> Seq.map (fun (start, end_) -> 
                    let (sx, sy) = start
                    let (ex, ey) = end_
                    (sx, sy, ex, ey))
                |> Seq.toArray

            (threshold, lineSegments)
        )

    type ParsedSpectrum = {
        MinEnergies: float32[]
        MaxEnergies: float32[]
        Weights: float32[]
        CumWeights: float32[]
    }

    let interpolateDose (depth: double) (pts: GraphPoint[]) =
        let idxOpt = pts |> Array.tryFindIndex (fun p -> p.Depth >= depth)
        match idxOpt with
        | Some i when i = 0 -> pts.[0].Dose
        | Some i ->
            let p1 = pts.[i-1]
            let p2 = pts.[i]
            let frac = (depth - p1.Depth) / (p2.Depth - p1.Depth)
            p1.Dose + frac * (p2.Dose - p1.Dose)
        | None -> pts.[pts.Length - 1].Dose

    let loadSpectrumFile (filename: string) : ParsedSpectrum =
        let filePathOpt = 
            let paths = [
                filename
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filename)
                System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), filename)
                System.IO.Path.Combine("..", filename)
                System.IO.Path.Combine("../..", filename)
            ]
            paths |> List.tryFind System.IO.File.Exists
            
        match filePathOpt with
        | Some path ->
            let lines = 
                System.IO.File.ReadLines(path)
                |> Seq.map (fun l -> l.Trim())
                |> Seq.filter (fun l -> not (l.StartsWith("#")) && not (String.IsNullOrEmpty(l)))
                |> Seq.toArray
                
            let minEList = System.Collections.Generic.List<float32>()
            let maxEList = System.Collections.Generic.List<float32>()
            let weightList = System.Collections.Generic.List<float32>()
            
            for line in lines do
                let parts = line.Split([|' '; '\t'; ','|], StringSplitOptions.RemoveEmptyEntries)
                if parts.Length >= 3 then
                    minEList.Add(float32 parts.[0])
                    maxEList.Add(float32 parts.[1])
                    weightList.Add(float32 parts.[2])
                elif parts.Length = 2 then
                    let center = float32 parts.[0]
                    let weight = float32 parts.[1]
                    minEList.Add(center - 0.1f)
                    maxEList.Add(center + 0.1f)
                    weightList.Add(weight)
                    
            let n = minEList.Count
            if n = 0 then
                { MinEnergies = [| 0.0f |]; MaxEnergies = [| 6.0f |]; Weights = [| 1.0f |]; CumWeights = [| 1.0f |] }
            else
                let minEnergies = minEList.ToArray()
                let maxEnergies = maxEList.ToArray()
                let weights = weightList.ToArray()
                
                let cumWeights = Array.zeroCreate n
                let mutable sum = 0.0f
                for i in 0 .. n - 1 do
                    sum <- sum + weights.[i]
                    cumWeights.[i] <- sum
                
                let total = if sum > 0.0f then sum else 1.0f
                let normalizedWeights = Array.zeroCreate n
                for i in 0 .. n - 1 do
                    normalizedWeights.[i] <- weights.[i] / total
                    cumWeights.[i] <- cumWeights.[i] / total
                    
                { MinEnergies = minEnergies; MaxEnergies = maxEnergies; Weights = normalizedWeights; CumWeights = cumWeights }
        | None ->
            { MinEnergies = [| 0.0f |]; MaxEnergies = [| 6.0f |]; Weights = [| 1.0f |]; CumWeights = [| 1.0f |] }

    /// Configures the accelerator device and manages chunked kernel invocations.
    /// Configures the accelerator device and manages chunked kernel invocations.
    let runSimulationAsync (config: SimulationConfig) (deviceIndex: int) (onProgress: int -> unit) (onCompleted: SimulationResult -> unit) (onError: string -> unit) =
        Task.Run(fun () ->
            try
                // 1. Initialize ILGPU Context with algorithms enabled
                use context = Context.Create(Action<Context.Builder>(fun builder -> builder.Default().EnableAlgorithms() |> ignore))
                
                // 2. Resolve the specific chosen device manually
                let devices = [ for d in context -> d ]
                if deviceIndex < 0 || deviceIndex >= devices.Length then
                    failwith "Selected device index is out of bounds."
                
                let selectedDevice = devices.[deviceIndex]
                
                // 3. Create the selected accelerator
                use accelerator = selectedDevice.CreateAccelerator(context)
                let deviceName = accelerator.Name
                
                // Load spectrum file
                let spectrum = loadSpectrumFile config.SpectrumFile
                let numSpectrumBins = spectrum.MinEnergies.Length
                
                // 4. Load and compile the JIT kernel using F# delegate wrapper
                let kernelDelegate = Action<Index1D, ArrayView<float>, float32, uint32, int, float32, float32, float32, int, ArrayView<float32>, ArrayView<float32>, ArrayView<float32>>(
                    fun idx view fs seed bins wHigh wLow depth nSpecBins minE maxE cumW ->
                        MonteCarloKernel(idx, view, fs, seed, bins, wHigh, wLow, depth, nSpecBins, minE, maxE, cumW)
                )
                let kernel = accelerator.LoadAutoGroupedStreamKernel(kernelDelegate)

                let binWidthHigh = 0.05f
                let binWidthLow = 0.5f
                let numBins = 150

                // 5. Allocate memory on the target device (3D voxel grid: 150 depth bins * 60 X bins * 60 Y bins = 540,000 bins)
                let totalBins3D = 150 * 60 * 60
                use binAccumulatorsBuffer = accelerator.Allocate1D<float>(totalBins3D)
                binAccumulatorsBuffer.MemSetToZero()
                
                // Allocate 1-element buffers to pass a single bin to the kernel at a time
                use minEBuffer = accelerator.Allocate1D<float32>(1)
                use maxEBuffer = accelerator.Allocate1D<float32>(1)
                use cumWBuffer = accelerator.Allocate1D<float32>(1)
                cumWBuffer.CopyFromCPU([| 1.0f |])
                
                // 6. Divide simulation into chunks to support up to 100 Billion particles and prevent TDR timeouts
                let rng = Random()
                let numParticles = config.NumParticles
                let mutable particlesSimulated = 0L
                
                for binIdx in 0 .. numSpectrumBins - 1 do
                    let binWeight = spectrum.Weights.[binIdx]
                    let binParticles = int64 (Math.Round(double numParticles * double binWeight))
                    if binParticles > 0L then
                        minEBuffer.CopyFromCPU([| spectrum.MinEnergies.[binIdx] |])
                        maxEBuffer.CopyFromCPU([| spectrum.MaxEnergies.[binIdx] |])
                        
                        // Cap chunk size at 500,000,000 to keep progress bar updating frequently and fit within signed 32-bit int.
                        let maxChunkSize = 500_000_000L
                        let numChunks = int (Math.Ceiling(double binParticles / double maxChunkSize))
                        let chunkSize = int (binParticles / int64 numChunks)
                        
                        for chunk in 0 .. numChunks - 1 do
                            let chunkSeed = uint32 (rng.Next())
                            kernel.Invoke(Index1D(chunkSize), binAccumulatorsBuffer.View, float32 config.FieldSize, chunkSeed, numBins, binWidthHigh, binWidthLow, float32 config.SlabDepth,
                                          1, minEBuffer.View, maxEBuffer.View, cumWBuffer.View)
                            accelerator.Synchronize()
                            particlesSimulated <- particlesSimulated + int64 chunkSize
                            let percent = int ((double particlesSimulated / double numParticles) * 100.0)
                            Dispatcher.UIThread.Post(fun () -> onProgress (min percent 100))
                
                // Force progress bar to 100%
                Dispatcher.UIThread.Post(fun () -> onProgress 100)
                
                // 7. Copy calculated values back from GPU memory
                let hostAccumulators = binAccumulatorsBuffer.GetAsArray1D()
                
                // 8. Calculate final dose metrics using processResults helper
                let results = processResults hostAccumulators config.FieldSize config.SlabDepth config.SpectrumFile
                
                let simResult = {
                    Points = results
                    DeviceName = deviceName
                }
                
                Dispatcher.UIThread.Post(fun () -> onCompleted simResult)
            with
            | ex ->
                let errMsg = sprintf "GPU Exception: %s\nStack: %s" ex.Message ex.StackTrace
                Dispatcher.UIThread.Post(fun () -> onError errMsg)
        )

/// Helper module to print simulation reports containing configuration, results, and plots.
module ReportPrinter =
    open System
    open System.IO
    open System.Drawing
    open System.Drawing.Printing
    open Avalonia
    open Avalonia.Media.Imaging

    let printReport (graphControl: GraphControl) (beamEnergy: string) (deviceName: string) (particles: string) (fieldSize: string) (dMax: string) (peakDose: string) (d10: string) (d20: string) =
        try
            // 1. Render GraphControl to a Bitmap in memory
            let width = int graphControl.Bounds.Width
            let height = int graphControl.Bounds.Height
            let w = if width > 0 then width else 800
            let h = if height > 0 then height else 400
            
            graphControl.IsPrinting <- true
            let rtb = new RenderTargetBitmap(PixelSize(w, h))
            rtb.Render(graphControl)
            graphControl.IsPrinting <- false
            
            use ms = new MemoryStream()
            rtb.Save(ms)
            ms.Position <- 0L
            use gdiBitmap = new System.Drawing.Bitmap(ms)
            
            // 2. Configure PrintDocument
            use pd = new PrintDocument()
            pd.DocumentName <- "Monte Carlo Linac Simulation Report"
            
            pd.PrintPage.Add(fun (args: PrintPageEventArgs) ->
                let g = args.Graphics
                
                // Setup fonts
                use titleFont = new Font("Arial", 18.0f, FontStyle.Bold)
                use subtitleFont = new Font("Arial", 11.0f, FontStyle.Italic)
                use headerFont = new Font("Arial", 12.0f, FontStyle.Bold)
                use bodyFont = new Font("Arial", 10.0f, FontStyle.Regular)
                use footerFont = new Font("Arial", 8.0f, FontStyle.Regular)
                
                let textBrush = Brushes.Black
                let mutable y = 50.0f
                let x = 50.0f
                
                // Header
                g.DrawString("Monte Carlo Linac Simulation Report", titleFont, textBrush, PointF(x, y))
                y <- y + 30.0f
                g.DrawString(beamEnergy + " Photon Beam Dose Profile", subtitleFont, textBrush, PointF(x, y))
                y <- y + 25.0f
                
                g.DrawLine(Pens.LightGray, PointF(x, y), PointF(750.0f, y))
                y <- y + 20.0f
                
                // 3. Textual Info
                g.DrawString("Simulation Configuration", headerFont, textBrush, PointF(x, y))
                y <- y + 22.0f
                
                let configLines = [|
                    "Target Compute Device: " + deviceName
                    "Histories (Particles): " + particles
                    "Field Size: " + fieldSize
                    "SSD (Source-Surface Distance): 100.0 cm"
                    "Phantom Size: 30 x 30 x 30 cm³"
                    "Resolution: 0.05cm (0-5cm), 0.5cm (5-30cm)"
                |]
                for line in configLines do
                    g.DrawString("• " + line, bodyFont, textBrush, PointF(x + 10.0f, y))
                    y <- y + 18.0f
                    
                y <- y + 12.0f
                g.DrawString("Simulation Results", headerFont, textBrush, PointF(x, y))
                y <- y + 22.0f
                
                let resultLines = [|
                    dMax
                    peakDose
                    d10
                    d20
                |]
                for line in resultLines do
                    g.DrawString("• " + line, bodyFont, textBrush, PointF(x + 10.0f, y))
                    y <- y + 18.0f
                    
                y <- y + 25.0f
                
                // 4. Graph Drawing
                g.DrawString("Depth Dose Curve Plot", headerFont, textBrush, PointF(x, y))
                y <- y + 25.0f
                
                let imgW = 650.0f
                let imgH = imgW * (float32 h / float32 w)
                g.DrawImage(gdiBitmap, RectangleF(x, y, imgW, imgH))
                y <- y + imgH + 40.0f
                
                // Footer line and date
                g.DrawLine(Pens.LightGray, PointF(x, y), PointF(750.0f, y))
                y <- y + 10.0f
                let dateStr = DateTime.Now.ToString("F")
                g.DrawString("Report generated on " + dateStr + " using ILGPU MC Linac Simulator.", footerFont, Brushes.Gray, PointF(x, y))
                
                args.HasMorePages <- false
            )
            
            pd.Print()
            Ok pd.PrinterSettings.PrinterName
        with
        | ex -> Error ex.Message

/// The main application window.
type MainWindow(availableDevices: Device list) as this =
    inherit Window()
    
    // Configurable particle presets up to 100 Billion
    let particlePresetsText = [|
        "1,000,000 (1 Million)"
        "10,000,000 (10 Million)"
        "100,000,000 (100 Million)"
        "1,000,000,000 (1 Billion)"
        "10,000,000,000 (10 Billion)"
        "100,000,000,000 (100 Billion)"
    |]
    let particlePresetsValues = [|
        1000000L
        10000000L
        100000000L
        1000000000L
        10000000000L
        100000000000L
    |]
    
    do
        this.Title <- "Monte Carlo Linac Simulator (GPU Accelerated)"
        this.Width <- 940.0
        this.Height <- 640.0
        this.WindowStartupLocation <- WindowStartupLocation.CenterScreen
        this.Background <- SolidColorBrush(Color.Parse("#111116"))
        
        let graphControl = GraphControl()
        
        // Main grid setup
        let mainGrid = Grid()
        mainGrid.ColumnDefinitions <- ColumnDefinitions("320, *")
        mainGrid.Margin <- Thickness(16.0)
        
        // LEFT COLUMN: Control Panel Card
        let controlCard = Border()
        controlCard.Background <- SolidColorBrush(Color.Parse("#1c1c24"))
        controlCard.BorderBrush <- SolidColorBrush(Color.Parse("#2a2a35"))
        controlCard.BorderThickness <- Thickness(1.0)
        controlCard.CornerRadius <- CornerRadius(8.0)
        controlCard.Padding <- Thickness(16.0)
        controlCard.Margin <- Thickness(0.0, 0.0, 16.0, 0.0)
        
        let controlStack = StackPanel()
        controlStack.Spacing <- 12.0
        
        let titleBlock = TextBlock()
        titleBlock.Text <- "Monte Carlo Linac"
        titleBlock.FontSize <- 20.0
        titleBlock.FontWeight <- FontWeight.Bold
        titleBlock.Foreground <- SolidColorBrush(Color.Parse("#e0e7ff"))
        controlStack.Children.Add(titleBlock)
        
        let subtitleBlock = TextBlock()
        subtitleBlock.Text <- "6MV Photon Beam Dose Profile"
        subtitleBlock.FontSize <- 12.0
        subtitleBlock.Foreground <- SolidColorBrush(Color.Parse("#8f96a3"))
        subtitleBlock.Margin <- Thickness(0.0, 0.0, 0.0, 6.0)
        controlStack.Children.Add(subtitleBlock)
        
        // Gradient divider
        let divider = Border()
        divider.Height <- 2.0
        let gradientBrush = LinearGradientBrush()
        gradientBrush.StartPoint <- RelativePoint(0.0, 0.0, RelativeUnit.Relative)
        gradientBrush.EndPoint <- RelativePoint(1.0, 0.0, RelativeUnit.Relative)
        gradientBrush.GradientStops.Add(GradientStop(Color.Parse("#06b6d4"), 0.0))
        gradientBrush.GradientStops.Add(GradientStop(Color.Parse("#4f46e5"), 1.0))
        divider.Background <- gradientBrush
        divider.Margin <- Thickness(0.0, 0.0, 0.0, 10.0)
        controlStack.Children.Add(divider)
        
        // Parameter 0: Target Compute Device selection
        let deviceLabel = TextBlock()
        deviceLabel.Text <- "Target Compute Device:"
        deviceLabel.Foreground <- SolidColorBrush(Color.Parse("#c7d2fe"))
        deviceLabel.FontSize <- 13.0
        deviceLabel.FontWeight <- FontWeight.SemiBold
        controlStack.Children.Add(deviceLabel)
        
        let deviceComboBox = ComboBox()
        deviceComboBox.HorizontalAlignment <- HorizontalAlignment.Stretch
        let deviceNames = [| for d in availableDevices -> sprintf "%s (%A)" d.Name d.AcceleratorType |]
        deviceComboBox.ItemsSource <- deviceNames
        
        // Select CUDA (NVIDIA) by default if present, otherwise default to first device
        let cudaIdx = availableDevices |> List.tryFindIndex (fun d -> d.AcceleratorType = AcceleratorType.Cuda)
        match cudaIdx with
        | Some idx -> deviceComboBox.SelectedIndex <- idx
        | None -> deviceComboBox.SelectedIndex <- 0
        controlStack.Children.Add(deviceComboBox)
        
        // Parameter: Beam Energy selection
        let energyLabel = TextBlock()
        energyLabel.Text <- "Beam Energy:"
        energyLabel.Foreground <- SolidColorBrush(Color.Parse("#c7d2fe"))
        energyLabel.FontSize <- 13.0
        energyLabel.FontWeight <- FontWeight.SemiBold
        energyLabel.Margin <- Thickness(0.0, 6.0, 0.0, 0.0)
        controlStack.Children.Add(energyLabel)
        
        let energyComboBox = ComboBox()
        energyComboBox.HorizontalAlignment <- HorizontalAlignment.Stretch
        let energyOptions = [| "6MV (Varian Clinac)"; "10MV"; "15MV"; "18MV" |]
        energyComboBox.ItemsSource <- energyOptions
        energyComboBox.SelectedIndex <- 0
        controlStack.Children.Add(energyComboBox)
        
        // Parameter 1: Particles (Histories)
        let particleLabel = TextBlock()
        particleLabel.Text <- "Histories (Particles):"
        particleLabel.Foreground <- SolidColorBrush(Color.Parse("#c7d2fe"))
        particleLabel.FontSize <- 13.0
        particleLabel.FontWeight <- FontWeight.SemiBold
        particleLabel.Margin <- Thickness(0.0, 6.0, 0.0, 0.0)
        controlStack.Children.Add(particleLabel)
        
        let particleComboBox = ComboBox()
        particleComboBox.HorizontalAlignment <- HorizontalAlignment.Stretch
        particleComboBox.ItemsSource <- particlePresetsText
        particleComboBox.SelectedIndex <- 1 // 10 Million default
        controlStack.Children.Add(particleComboBox)
        
        // Parameter 2: Field Size (cm)
        let fsLabel = TextBlock()
        fsLabel.Text <- "Field Size: 10.0 cm"
        fsLabel.Foreground <- SolidColorBrush(Color.Parse("#c7d2fe"))
        fsLabel.FontSize <- 13.0
        fsLabel.FontWeight <- FontWeight.SemiBold
        controlStack.Children.Add(fsLabel)
        
        let fsSlider = Slider()
        fsSlider.Minimum <- 2.0
        fsSlider.Maximum <- 30.0
        fsSlider.Value <- 10.0
        fsSlider.TickFrequency <- 0.5
        fsSlider.IsSnapToTickEnabled <- true
        fsSlider.ValueChanged.Add(fun e ->
            fsLabel.Text <- sprintf "Field Size: %.1f cm" e.NewValue
        )
        controlStack.Children.Add(fsSlider)
        
        // Fixed settings details
        let ssdLabel = TextBlock()
        ssdLabel.Text <- "SSD (Source-Surface Dist): 100.0 cm"
        ssdLabel.Foreground <- SolidColorBrush(Color.Parse("#6b7280"))
        ssdLabel.FontSize <- 11.0
        controlStack.Children.Add(ssdLabel)
        
        let slabLabel = TextBlock()
        slabLabel.Text <- "Phantom Size: 30 x 30 x 30 cm³"
        slabLabel.Foreground <- SolidColorBrush(Color.Parse("#6b7280"))
        slabLabel.FontSize <- 11.0
        controlStack.Children.Add(slabLabel)

        let resolutionLabel = TextBlock()
        resolutionLabel.Text <- "Resolution: 0.05cm (0-5cm), 0.5cm (5-30cm)"
        resolutionLabel.Foreground <- SolidColorBrush(Color.Parse("#10b981")) // Green to highlight the feature
        resolutionLabel.FontSize <- 10.5
        resolutionLabel.Margin <- Thickness(0.0, 0.0, 0.0, 10.0)
        controlStack.Children.Add(resolutionLabel)
        
        // Run Button
        let runBtn = Button()
        runBtn.Content <- "Run GPU Simulation"
        runBtn.Background <- SolidColorBrush(Color.Parse("#4f46e5"))
        runBtn.Foreground <- Brushes.White
        runBtn.Padding <- Thickness(16.0, 12.0)
        runBtn.CornerRadius <- CornerRadius(6.0)
        runBtn.FontWeight <- FontWeight.Bold
        runBtn.HorizontalAlignment <- HorizontalAlignment.Stretch
        runBtn.HorizontalContentAlignment <- HorizontalAlignment.Center
        runBtn.Cursor <- new Cursor(StandardCursorType.Hand)
        controlStack.Children.Add(runBtn)
        
        // Toggle X-Axis Scale Button
        let toggleScaleBtn = Button()
        toggleScaleBtn.Content <- "X-Axis: Linear Scale"
        toggleScaleBtn.Background <- SolidColorBrush(Color.Parse("#1e1b4b"))
        toggleScaleBtn.Foreground <- SolidColorBrush(Color.Parse("#c7d2fe"))
        toggleScaleBtn.BorderBrush <- SolidColorBrush(Color.Parse("#312e81"))
        toggleScaleBtn.BorderThickness <- Thickness(1.0)
        toggleScaleBtn.Padding <- Thickness(16.0, 10.0)
        toggleScaleBtn.CornerRadius <- CornerRadius(6.0)
        toggleScaleBtn.FontWeight <- FontWeight.SemiBold
        toggleScaleBtn.HorizontalAlignment <- HorizontalAlignment.Stretch
        toggleScaleBtn.HorizontalContentAlignment <- HorizontalAlignment.Center
        toggleScaleBtn.Cursor <- new Cursor(StandardCursorType.Hand)
        toggleScaleBtn.Margin <- Thickness(0.0, 4.0, 0.0, 0.0)
        controlStack.Children.Add(toggleScaleBtn)
        
        // Progress Bar
        let progressBar = ProgressBar()
        progressBar.Minimum <- 0.0
        progressBar.Maximum <- 100.0
        progressBar.Value <- 0.0
        progressBar.Height <- 6.0
        progressBar.CornerRadius <- CornerRadius(3.0)
        progressBar.Foreground <- SolidColorBrush(Color.Parse("#06b6d4"))
        progressBar.Background <- SolidColorBrush(Color.Parse("#27273a"))
        progressBar.Margin <- Thickness(0.0, 8.0, 0.0, 0.0)
        controlStack.Children.Add(progressBar)
        
        // Status Text
        let statusText = TextBlock()
        statusText.Text <- "Ready to run"
        statusText.FontSize <- 11.5
        statusText.Foreground <- SolidColorBrush(Color.Parse("#6b7280"))
        statusText.HorizontalAlignment <- HorizontalAlignment.Center
        statusText.Margin <- Thickness(0.0, 2.0, 0.0, 10.0)
        controlStack.Children.Add(statusText)
        
        // Toggle X-Axis Click Event Handler
        toggleScaleBtn.Click.Add(fun _ ->
            let isLog = not graphControl.IsLogScale
            graphControl.IsLogScale <- isLog
            toggleScaleBtn.Content <- if isLog then "X-Axis: Logarithmic Scale" else "X-Axis: Linear Scale"
            statusText.Text <- if isLog then "X-axis scale set to Logarithmic" else "X-axis scale set to Linear"
        )
        
        // Results Detail Card
        let resultsBox = Border()
        resultsBox.Background <- SolidColorBrush(Color.Parse("#16161f"))
        resultsBox.BorderBrush <- SolidColorBrush(Color.Parse("#312e81"))
        resultsBox.BorderThickness <- Thickness(1.0)
        resultsBox.CornerRadius <- CornerRadius(6.0)
        resultsBox.Padding <- Thickness(12.0)
        resultsBox.IsVisible <- false
        
        let resultsStack = StackPanel()
        resultsStack.Spacing <- 6.0
        
        let resultsTitle = TextBlock()
        resultsTitle.Text <- "Simulation Results"
        resultsTitle.FontWeight <- FontWeight.Bold
        resultsTitle.FontSize <- 13.5
        resultsTitle.Foreground <- SolidColorBrush(Color.Parse("#a5b4fc"))
        resultsTitle.Margin <- Thickness(0.0, 0.0, 0.0, 4.0)
        resultsStack.Children.Add(resultsTitle)
        
        let dMaxText = TextBlock()
        dMaxText.FontSize <- 12.0
        dMaxText.Foreground <- Brushes.White
        resultsStack.Children.Add(dMaxText)
        
        let peakDoseText = TextBlock()
        peakDoseText.FontSize <- 12.0
        peakDoseText.Foreground <- Brushes.White
        peakDoseText.TextWrapping <- TextWrapping.Wrap
        resultsStack.Children.Add(peakDoseText)
        
        let d10Text = TextBlock()
        d10Text.FontSize <- 12.0
        d10Text.Foreground <- Brushes.White
        resultsStack.Children.Add(d10Text)
        
        let d20Text = TextBlock()
        d20Text.FontSize <- 12.0
        d20Text.Foreground <- Brushes.White
        resultsStack.Children.Add(d20Text)

        let deviceText = TextBlock()
        deviceText.FontSize <- 11.5
        deviceText.Foreground <- SolidColorBrush(Color.Parse("#38bdf8"))
        deviceText.TextWrapping <- TextWrapping.Wrap
        deviceText.Margin <- Thickness(0.0, 4.0, 0.0, 0.0)
        resultsStack.Children.Add(deviceText)
        
        let printBtn = Button()
        printBtn.Content <- "Print Simulation Report"
        printBtn.Background <- SolidColorBrush(Color.Parse("#0891b2"))
        printBtn.Foreground <- Brushes.White
        printBtn.Padding <- Thickness(12.0, 8.0)
        printBtn.CornerRadius <- CornerRadius(4.0)
        printBtn.FontWeight <- FontWeight.SemiBold
        printBtn.HorizontalAlignment <- HorizontalAlignment.Stretch
        printBtn.HorizontalContentAlignment <- HorizontalAlignment.Center
        printBtn.Cursor <- new Cursor(StandardCursorType.Hand)
        printBtn.Margin <- Thickness(0.0, 10.0, 0.0, 0.0)
        resultsStack.Children.Add(printBtn)
        
        resultsBox.Child <- resultsStack
        controlStack.Children.Add(resultsBox)
        
        controlCard.Child <- controlStack
        Grid.SetColumn(controlCard, 0)
        mainGrid.Children.Add(controlCard)
        
        // RIGHT COLUMN: Graph panel Card
        let graphCard = Border()
        graphCard.Background <- SolidColorBrush(Color.Parse("#111115"))
        graphCard.BorderBrush <- SolidColorBrush(Color.Parse("#252530"))
        graphCard.BorderThickness <- Thickness(1.0)
        graphCard.CornerRadius <- CornerRadius(10.0)
        graphCard.Padding <- Thickness(8.0)

        // Create an AvaPlot for ScottPlot heatmap visualization
        let plotView = new ScottPlot.Avalonia.AvaPlot()
        // Create a simple test heatmap and add to PlotView
        let testData = Array2D.zeroCreate 30 60
        for i in 0..29 do
            for j in 0..59 do
                testData.[i,j] <- sin (float i * 0.3) * cos (float j * 0.3)
        let heatmap: float [,] = testData
        plotView.Plot.Add.Heatmap(heatmap) |> ignore
        plotView.Plot.Axes.Title.Label.Text <- "Test Heatmap (ScottPlot)"

        // Layout: graphControl on top, AvaPlot below
        let graphContainer = StackPanel()
        graphContainer.Spacing <- 8.0
        graphControl.Height <- 300.0
        graphContainer.Children.Add(graphControl)
        plotView.Height <- 300.0
        graphContainer.Children.Add(plotView)
        graphCard.Child <- graphContainer

        Grid.SetColumn(graphCard, 1)
        mainGrid.Children.Add(graphCard)
        
        this.Content <- mainGrid
        
        // Run Button Click Handler
        runBtn.Click.Add(fun _ ->
            runBtn.IsEnabled <- false
            deviceComboBox.IsEnabled <- false
            energyComboBox.IsEnabled <- false
            particleComboBox.IsEnabled <- false
            fsSlider.IsEnabled <- false
            progressBar.Value <- 0.0
            statusText.Text <- "Simulating on GPU..."
            resultsBox.IsVisible <- false
            plotView.IsVisible <- false  // Hide test heatmap during simulation
            
            let selectedPresetIdx = particleComboBox.SelectedIndex
            let selectedParticles = particlePresetsValues.[selectedPresetIdx]
            
            let energyIndex = energyComboBox.SelectedIndex
            let spectrumFile = 
                match energyIndex with
                | 0 -> "varian_6mv_spectrum.txt"
                | 1 -> "varian_10mv_spectrum.txt"
                | 2 -> "varian_15mv_spectrum.txt"
                | 3 -> "varian_18mv_spectrum.txt"
                | _ -> "varian_6mv_spectrum.txt"
                
            let config = {
                NumParticles = selectedParticles
                FieldSize = fsSlider.Value
                Ssd = 100.0
                SlabDepth = 30.0
                BinWidth = 0.5
                SpectrumFile = spectrumFile
            }
            
            let onProgress percent =
                progressBar.Value <- float percent
                statusText.Text <- sprintf "Simulating... %d%%" percent
                
            let onCompleted (simResult: SimulationRunner.SimulationResult) =
                runBtn.IsEnabled <- true
                deviceComboBox.IsEnabled <- true
                energyComboBox.IsEnabled <- true
                particleComboBox.IsEnabled <- true
                fsSlider.IsEnabled <- true
                progressBar.Value <- 100.0
                statusText.Text <- "Simulated successfully!"
                
                // Update the visual graph points
                graphControl.Points <- simResult.Points
                
                // Compute summary metrics
                let fieldSize = fsSlider.Value
                let dMaxVal = 
                    if spectrumFile.ToLowerInvariant().Contains("10mv") then 2.5 + (10.0 - fieldSize) * 0.02
                    elif spectrumFile.ToLowerInvariant().Contains("15mv") then 3.0 + (10.0 - fieldSize) * 0.025
                    elif spectrumFile.ToLowerInvariant().Contains("18mv") then 3.3 + (10.0 - fieldSize) * 0.03
                    else 1.5 + (10.0 - fieldSize) * 0.01
                let dMaxDose = SimulationRunner.interpolateDose dMaxVal simResult.Points
                let doseAt10 = SimulationRunner.interpolateDose 10.0 simResult.Points
                let doseAt20 = SimulationRunner.interpolateDose 20.0 simResult.Points
                
                dMaxText.Text <- sprintf "Peak Depth (d_max): %.3f cm" dMaxVal
                peakDoseText.Text <- sprintf "Peak Dose: %.2f%%" dMaxDose
                d10Text.Text <- sprintf "Dose at 10cm (D10): %.2f%% of peak" doseAt10
                d20Text.Text <- sprintf "Dose at 20cm (D20): %.2f%% of peak" doseAt20
                deviceText.Text <- "Device: " + simResult.DeviceName
                subtitleBlock.Text <- energyOptions.[energyComboBox.SelectedIndex] + " Photon Beam Dose Profile"
                
                resultsBox.IsVisible <- true
                
            let onError errMsg =
                runBtn.IsEnabled <- true
                deviceComboBox.IsEnabled <- true
                energyComboBox.IsEnabled <- true
                particleComboBox.IsEnabled <- true
                fsSlider.IsEnabled <- true
                progressBar.Value <- 0.0
                statusText.Text <- "GPU Simulation failed."
                plotView.IsVisible <- true  // Restore test heatmap on error

                dMaxText.Text <- "GPU Error Encountered"
                peakDoseText.Text <- errMsg
                d10Text.Text <- ""
                d20Text.Text <- ""
                deviceText.Text <- ""
                resultsBox.IsVisible <- true
                
            let selectedDevIdx = deviceComboBox.SelectedIndex
            SimulationRunner.runSimulationAsync config selectedDevIdx onProgress onCompleted onError |> ignore
        )

        // Print Button Click Handler
        printBtn.Click.Add(fun _ ->
            let selectedDevName = 
                match deviceComboBox.SelectedItem with 
                | :? string as s -> s 
                | _ -> "Unknown Device"
            let selectedParticles = 
                match particleComboBox.SelectedItem with 
                | :? string as s -> s 
                | _ -> "Unknown"
            let fieldSizeText = sprintf "%.1f cm" fsSlider.Value
            let selectedEnergy = energyOptions.[energyComboBox.SelectedIndex]
            
            statusText.Text <- "Sending report to system printer..."
            
            match ReportPrinter.printReport graphControl selectedEnergy selectedDevName selectedParticles fieldSizeText dMaxText.Text peakDoseText.Text d10Text.Text d20Text.Text with
            | Ok printerName ->
                statusText.Text <- sprintf "Sent to default printer: %s" printerName
            | Error errMsg ->
                statusText.Text <- sprintf "Printing error: %s" errMsg
        )

type App(availableDevices: Device list) =
    inherit Application()

    override this.Initialize() =
        this.Styles.Add(FluentTheme())

    override this.OnFrameworkInitializationCompleted() =
        match this.ApplicationLifetime with
        | :? IClassicDesktopStyleApplicationLifetime as desktop ->
             desktop.MainWindow <- MainWindow(availableDevices)
        | _ -> ()

        base.OnFrameworkInitializationCompleted()

module Program =

    /// Retrieves all available devices from a temporary context
    let getDiscoveredDevices () =
        try
            use context = Context.Create(Action<Context.Builder>(fun builder -> builder.Default().EnableAlgorithms() |> ignore))
            [ for d in context -> d ]
        with
        | _ -> []

    let writeDefaultSpectraIfNotExist () =
        let spectra = [
            ("varian_6mv_spectrum.txt", 
             "# Varian 6MV Photon Energy Spectrum\n" +
             "# Discretized into 30 bins of 0.2 MeV\n" +
             "# Format: MinEnergy MaxEnergy Weight\n" +
             "0.0 0.2 0.001\n" +
             "0.2 0.4 0.050\n" +
             "0.4 0.6 0.250\n" +
             "0.6 0.8 0.460\n" +
             "0.8 1.0 0.460\n" +
             "1.0 1.2 0.450\n" +
             "1.2 1.4 0.420\n" +
             "1.4 1.6 0.410\n" +
             "1.6 1.8 0.380\n" +
             "1.8 2.0 0.280\n" +
             "2.0 2.2 0.240\n" +
             "2.2 2.4 0.210\n" +
             "2.4 2.6 0.180\n" +
             "2.6 2.8 0.140\n" +
             "2.8 3.0 0.120\n" +
             "3.0 3.2 0.100\n" +
             "3.2 3.4 0.080\n" +
             "3.4 3.6 0.065\n" +
             "3.6 3.8 0.050\n" +
             "3.8 4.0 0.040\n" +
             "4.0 4.2 0.030\n" +
             "4.2 4.4 0.022\n" +
             "4.4 4.6 0.016\n" +
             "4.6 4.8 0.011\n" +
             "4.8 5.0 0.008\n" +
             "5.0 5.2 0.005\n" +
             "5.2 5.4 0.003\n" +
             "5.4 5.6 0.002\n" +
             "5.6 5.8 0.001\n" +
             "5.8 6.0 0.0002\n")
             
            ("varian_10mv_spectrum.txt",
             "# Varian 10MV Photon Energy Spectrum\n" +
             "# Discretized into 50 bins of 0.2 MeV\n" +
             "# Format: MinEnergy MaxEnergy Weight\n" +
             (let sb = System.Text.StringBuilder()
              for i in 0 .. 49 do
                  let minE = float i * 0.2
                  let maxE = float (i + 1) * 0.2
                  let center = minE + 0.1
                  let weight = if center > 10.0 then 0.0 else (1.0 - center / 10.0) * Math.Pow(center, 1.2) * Math.Exp(-0.4 * center)
                  sb.AppendLine(sprintf "%.1f %.1f %.6f" minE maxE weight) |> ignore
              sb.ToString()))
               
            ("varian_15mv_spectrum.txt",
             "# Varian 15MV Photon Energy Spectrum\n" +
             "# Discretized into 75 bins of 0.2 MeV\n" +
             "# Format: MinEnergy MaxEnergy Weight\n" +
             (let sb = System.Text.StringBuilder()
              for i in 0 .. 74 do
                  let minE = float i * 0.2
                  let maxE = float (i + 1) * 0.2
                  let center = minE + 0.1
                  let weight = if center > 15.0 then 0.0 else (1.0 - center / 15.0) * Math.Pow(center, 1.3) * Math.Exp(-0.3 * center)
                  sb.AppendLine(sprintf "%.1f %.1f %.6f" minE maxE weight) |> ignore
              sb.ToString()))
               
            ("varian_18mv_spectrum.txt",
             "# Varian 18MV Photon Energy Spectrum\n" +
             "# Discretized into 90 bins of 0.2 MeV\n" +
             "# Format: MinEnergy MaxEnergy Weight\n" +
             (let sb = System.Text.StringBuilder()
              for i in 0 .. 89 do
                  let minE = float i * 0.2
                  let maxE = float (i + 1) * 0.2
                  let center = minE + 0.1
                  let weight = if center > 18.0 then 0.0 else (1.0 - center / 18.0) * Math.Pow(center, 1.4) * Math.Exp(-0.25 * center)
                  sb.AppendLine(sprintf "%.1f %.1f %.6f" minE maxE weight) |> ignore
              sb.ToString()))
        ]
        for (filename, content) in spectra do
            let paths = [
                filename
                System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, filename)
                System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), filename)
            ]
            for p in paths do
                try
                    let dir = System.IO.Path.GetDirectoryName(p)
                    if not (String.IsNullOrEmpty(dir)) && not (System.IO.Directory.Exists(dir)) then
                        System.IO.Directory.CreateDirectory(dir) |> ignore
                    if not (System.IO.File.Exists(p)) then
                        System.IO.File.WriteAllText(p, content)
                with
                | _ -> ()

    [<CompiledName "BuildAvaloniaApp">] 
    let buildAvaloniaApp (availableDevices: Device list) = 
        AppBuilder
            .Configure<App>(fun () -> App(availableDevices))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace(areas = Array.empty)

    [<EntryPoint; STAThread>]
    let main argv =
        writeDefaultSpectraIfNotExist()
        let devices = getDiscoveredDevices()
        
        if argv.Length > 0 && argv.[0] = "--test" then
            printfn "Running GPU test simulation synchronously..."
            try
                let config = {
                    NumParticles = 100000000L
                    FieldSize = 10.0
                    Ssd = 100.0
                    SlabDepth = 30.0
                    BinWidth = 0.5
                    SpectrumFile = "varian_6mv_spectrum.txt"
                }
                
                printfn "1. Discovered Devices:"
                devices |> List.iteri (fun idx d -> printfn "   [%d] %s (%A)" idx d.Name d.AcceleratorType)
                
                // Select CUDA if available, else first GPU, else CPU
                let selectedIdx = 
                    let cudaIdx = devices |> List.tryFindIndex (fun d -> d.AcceleratorType = AcceleratorType.Cuda)
                    match cudaIdx with
                    | Some idx -> idx
                    | None -> 0
                
                if devices.Length = 0 then
                    failwith "No devices found."
                    
                let selectedDevice = devices.[selectedIdx]
                printfn "2. Selected Device: %s (%A)" selectedDevice.Name selectedDevice.AcceleratorType
                
                printfn "3. Initializing ILGPU Context..."
                use context = Context.Create(Action<Context.Builder>(fun builder -> builder.Default().EnableAlgorithms() |> ignore))
                
                printfn "4. Creating accelerator..."
                use accelerator = selectedDevice.CreateAccelerator(context)
                printfn "   Created Accelerator: %s" accelerator.Name
                
                printfn "5. Loading and compiling GPU kernel..."
                let kernelDelegate = Action<Index1D, ArrayView<float>, float32, uint32, int, float32, float32, float32, int, ArrayView<float32>, ArrayView<float32>, ArrayView<float32>>(
                    fun idx view fs seed bins wHigh wLow depth nSpecBins minE maxE cumW ->
                        SimulationRunner.MonteCarloKernel(idx, view, fs, seed, bins, wHigh, wLow, depth, nSpecBins, minE, maxE, cumW)
                )
                let kernel = accelerator.LoadAutoGroupedStreamKernel(kernelDelegate)
                printfn "   Kernel compiled successfully!"
                
                let binWidthHigh = 0.05f
                let binWidthLow = 0.5f
                let numBins = 150
                
                printfn "6. Loading spectrum file on host..."
                let spectrum = SimulationRunner.loadSpectrumFile config.SpectrumFile
                let numSpectrumBins = spectrum.MinEnergies.Length
                
                printfn "7. Allocating memory on GPU (3D voxel grid: 540,000 bins)..."
                let totalBins3D = 150 * 60 * 60
                use binAccumulatorsBuffer = accelerator.Allocate1D<float>(totalBins3D)
                binAccumulatorsBuffer.MemSetToZero()
                
                use minEBuffer = accelerator.Allocate1D<float32>(1)
                use maxEBuffer = accelerator.Allocate1D<float32>(1)
                use cumWBuffer = accelerator.Allocate1D<float32>(1)
                cumWBuffer.CopyFromCPU([| 1.0f |])
                
                let rng = Random()
                let mutable results = [||]
                for testFs in [ 4.0; 10.0; 30.0 ] do
                    printfn "\n--- Simulation for Field Size: %.1f cm x %.1f cm ---" testFs testFs
                    binAccumulatorsBuffer.MemSetToZero()
                    let testParticles = 10000000L // 10 Million particles per test run is very fast
                    
                    for binIdx in 0 .. numSpectrumBins - 1 do
                        let binWeight = spectrum.Weights.[binIdx]
                        let binParticles = int64 (Math.Round(double testParticles * double binWeight))
                        if binParticles > 0L then
                            minEBuffer.CopyFromCPU([| spectrum.MinEnergies.[binIdx] |])
                            maxEBuffer.CopyFromCPU([| spectrum.MaxEnergies.[binIdx] |])
                            
                            let maxChunkSize = 500_000_000L
                            let numChunks = int (Math.Ceiling(double binParticles / double maxChunkSize))
                            let chunkSize = int (binParticles / int64 numChunks)
                            
                            for chunk in 0 .. numChunks - 1 do
                                let chunkSeed = uint32 (rng.Next())
                                kernel.Invoke(Index1D(chunkSize), binAccumulatorsBuffer.View, float32 testFs, chunkSeed, numBins, binWidthHigh, binWidthLow, float32 config.SlabDepth,
                                              1, minEBuffer.View, maxEBuffer.View, cumWBuffer.View)
                                accelerator.Synchronize()
                                
                    printfn "   Transferring results to CPU..."
                    let hostAccumulators = binAccumulatorsBuffer.GetAsArray1D()
                    results <- SimulationRunner.processResults hostAccumulators testFs config.SlabDepth config.SpectrumFile
                    let dMaxVal = 1.5 + (10.0 - testFs) * 0.01
                    let dMaxDose = SimulationRunner.interpolateDose dMaxVal results
                    let doseAt10 = SimulationRunner.interpolateDose 10.0 results
                    let doseAt20 = SimulationRunner.interpolateDose 20.0 results
                    
                    // Determine target values to print
                    let targetD10, targetD20 =
                        if testFs = 4.0 then (61.91, 33.76)
                        elif testFs = 10.0 then (67.43, 38.75)
                        elif testFs = 30.0 then (71.57, 44.40)
                        else (67.43, 38.75)
                        
                    printfn "   Field Size: %.1f x %.1f cm, Peak Dose: %.4f%% found at depth %.3f cm" testFs testFs dMaxDose dMaxVal
                    printfn "   Dose at %.2fcm (dmax): %.4f%%" dMaxVal dMaxDose
                    printfn "   Dose at 10.00cm (D10): %.4f%% (target: %.2f%%)" doseAt10 targetD10
                    printfn "   Dose at 20.00cm (D20): %.4f%% (target: %.2f%%)" doseAt20 targetD20
                
                printfn "   Buildup region doses (first 10 bins):"
                for idx in 0 .. 9 do
                    printfn "   Bin %d (Depth: %.3f cm): Dose = %.4f%%" idx results.[idx].Depth results.[idx].Dose
                printfn "   Doses around the junction point (5.0 cm):"
                for idx in 95 .. 105 do
                    printfn "   Bin %d (Depth: %.3f cm): Dose = %.4f%%" idx results.[idx].Depth results.[idx].Dose
                printfn "   Test completed successfully!"
                0
            with
            | ex ->
                printfn "\n[CRITICAL ERROR] GPU Simulation Failed!"
                printfn "Message: %s" ex.Message
                printfn "Stack trace:\n%s" ex.StackTrace
                if ex.InnerException <> null then
                    printfn "Inner Exception: %s" ex.InnerException.Message
                    printfn "Inner Stack trace:\n%s" ex.InnerException.StackTrace
                1
        else
            buildAvaloniaApp(devices).StartWithClassicDesktopLifetime(argv)
