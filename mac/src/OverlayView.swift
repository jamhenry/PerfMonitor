// ============================================================================
//  OverlayView —— 无边框悬浮面板（自绘，坐标与 Windows 版一一对应）
//  · 三档尺寸：紧凑（2×2 瓷砖）/ 标准（进度条）/ 统计图（折线走势）
//  · 头部：更新频率选择、主题（深色 / 液态玻璃）、置顶、上/下箭头、100% 刻度
// ============================================================================

import Cocoa

final class OverlayView: NSView {

    let cfg: Config
    let sampler: Sampler
    weak var controller: OverlayController?

    static let metricNames = ["CPU", "内存", "磁盘", "网络"]

    // ------------------------------------------------------------------
    //  尺寸常量
    // ------------------------------------------------------------------
    private let padX: CGFloat = 15
    private let btnSize: CGFloat = 24
    private let headerH: CGFloat = 42
    private let footerH: CGFloat = 27
    private let tileH: CGFloat = 54
    private let tileGap: CGFloat = 8
    private let chartH: CGFloat = 34
    private let historyPoints = 60

    // ------------------------------------------------------------------
    //  字体
    // ------------------------------------------------------------------
    private lazy var fLabel = NSFont.systemFont(ofSize: 9, weight: .semibold)
    private lazy var fPct = NSFont.monospacedDigitSystemFont(ofSize: 10.5, weight: .bold)
    private lazy var fTileValue = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .bold)
    private lazy var fFreq = NSFont.systemFont(ofSize: 8.3, weight: .semibold)
    private lazy var fDetail = NSFont.systemFont(ofSize: 7.5, weight: .regular)
    private lazy var fFooter = NSFont.systemFont(ofSize: 7.2, weight: .regular)
    private lazy var fLive = NSFont.systemFont(ofSize: 7, weight: .bold)

    private lazy var lineHeight: CGFloat = max(lineHeightOf(fLabel), lineHeightOf(fPct))
    private lazy var detailLineHeight = lineHeightOf(fDetail)

    private func lineHeightOf(_ f: NSFont) -> CGFloat {
        return ceil(NSLayoutManager().defaultLineHeight(for: f))
    }

    private lazy var rowHeight: CGFloat =
        6 + lineHeight + 4 + 5 + 3 + detailLineHeight + 6
    private lazy var chartRowHeight: CGFloat =
        4 + lineHeight + 2 + chartH + 8

    // ------------------------------------------------------------------
    //  运行状态
    // ------------------------------------------------------------------
    private var target = [Double](repeating: 0, count: 4)
    private var shown = [Double](repeating: 0, count: 4)
    private var available = [Bool](repeating: false, count: 4)
    private var detailText = [String](repeating: "正在采样…", count: 4)
    private var history = [[Double]]()
    private var histHead = [Int](repeating: 0, count: 4)
    private var histCount = [Int](repeating: 0, count: 4)
    private var lastSampleId = -1

    private lazy var chipShort = ChipInfo.shortChip(ChipInfo.cpuName)

    private var hoverTheme = false, hoverPin = false, hoverFreq = false
    private var hoverUp = false, hoverDown = false, hoverScale = false
    private var pressedTheme = false, pressedPin = false, pressedFreq = false
    private var pressedUp = false, pressedDown = false, pressedScale = false
    private var dragging = false
    private var dragMoved = false
    private var dragStartScreen = NSPoint.zero
    private var dragStartOrigin = NSPoint.zero
    private var tracking: NSTrackingArea?

    var glass: Bool { return cfg.themeMode == 1 }

    // ------------------------------------------------------------------
    //  颜色
    // ------------------------------------------------------------------
    private func rgb(_ r: Int, _ g: Int, _ b: Int, _ a: CGFloat = 1) -> NSColor {
        return NSColor(srgbRed: CGFloat(r) / 255, green: CGFloat(g) / 255,
                       blue: CGFloat(b) / 255, alpha: a)
    }

    private var darkColors: [NSColor] {
        return [rgb(82, 162, 255), rgb(173, 139, 255), rgb(255, 179, 84), rgb(70, 211, 232)]
    }
    private var glassColors: [NSColor] {
        return [rgb(28, 112, 245), rgb(124, 90, 234), rgb(198, 126, 12), rgb(6, 144, 172)]
    }
    private func metricColor(_ i: Int) -> NSColor {
        return glass ? glassColors[i] : darkColors[i]
    }

    private var textMain: NSColor { return glass ? rgb(24, 34, 48) : rgb(231, 237, 246) }
    private var textDim: NSColor { return glass ? rgb(82, 97, 118) : rgb(140, 152, 170) }
    private var textFaint: NSColor { return glass ? rgb(118, 133, 152) : rgb(97, 110, 128) }
    private var accent: NSColor { return glass ? rgb(28, 110, 246) : rgb(82, 162, 255) }
    private var trackColor: NSColor { return glass ? rgb(201, 215, 230) : rgb(31, 41, 55) }
    private var warnColor: NSColor { return glass ? rgb(226, 55, 74) : rgb(255, 94, 109) }
    private var liveColor: NSColor { return glass ? rgb(10, 160, 102) : rgb(71, 224, 148) }
    private var hoverTint: NSColor { return glass ? rgb(40, 80, 120) : .white }

    private var cornerRadius: CGFloat { return glass ? 18 : 16 }

    // ------------------------------------------------------------------
    //  初始化
    // ------------------------------------------------------------------
    init(cfg: Config, sampler: Sampler) {
        self.cfg = cfg
        self.sampler = sampler
        super.init(frame: NSRect(x: 0, y: 0, width: 250, height: 200))
        for _ in 0..<4 {
            history.append([Double](repeating: 0, count: historyPoints))
        }
    }

    required init?(coder: NSCoder) { fatalError("not supported") }

    override var isFlipped: Bool { return true }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let t = tracking { removeTrackingArea(t) }
        let t = NSTrackingArea(rect: .zero,
                               options: [.mouseEnteredAndExited, .mouseMoved,
                                         .activeAlways, .inVisibleRect],
                               owner: self, userInfo: nil)
        addTrackingArea(t)
        tracking = t
    }

    // ------------------------------------------------------------------
    //  布局
    // ------------------------------------------------------------------
    func measureSize(_ mode: Int) -> NSSize {
        if mode <= 0 {
            return NSSize(width: 250, height: headerH + 4 + tileH * 2 + tileGap + 6)
        }
        let width: CGFloat = mode >= 2 ? 280 : 250
        if mode >= 2 {
            return NSSize(width: width, height: headerH + 2 + chartRowHeight * 4 + footerH)
        }
        return NSSize(width: width, height: headerH + 2 + rowHeight * 4 + footerH)
    }

    private var rightSlot: NSRect {
        return NSRect(x: bounds.width - padX - btnSize, y: (headerH - btnSize) / 2,
                      width: btnSize, height: btnSize)
    }

    private func prevSlot(_ r: NSRect) -> NSRect {
        return NSRect(x: r.minX - btnSize - 4, y: r.minY, width: btnSize, height: btnSize)
    }

    private var downRect: NSRect {
        return cfg.sizeMode <= 1 ? rightSlot : .zero
    }
    private var upRect: NSRect {
        if cfg.sizeMode == 2 { return rightSlot }
        if cfg.sizeMode == 1 { return prevSlot(rightSlot) }
        return .zero
    }
    private var pinRect: NSRect {
        return cfg.sizeMode == 1 ? prevSlot(prevSlot(rightSlot)) : prevSlot(rightSlot)
    }
    private var themeRect: NSRect {
        return prevSlot(pinRect)
    }

    private func textWidth(_ s: String, _ font: NSFont) -> CGFloat {
        return (s as NSString).size(withAttributes: [.font: font]).width
    }

    private var freqLabel: String {
        if cfg.updateMs < 1000 { return "0.5" }
        return String(cfg.updateMs / 1000)
    }

    private var freqRect: NSRect {
        let x = padX + 26
        let tw = textWidth(freqLabel, fFreq)
        var w = 3 + 11 + 2 + tw + 3 + 11 + 1
        let maxW = themeRect.minX - 6 - x
        if w > maxW { w = max(28, maxW) }
        return NSRect(x: x, y: (headerH - 21) / 2, width: w, height: 21)
    }

    private var scaleRect: NSRect {
        guard cfg.sizeMode == 2 else { return .zero }
        let w: CGFloat = 38
        let left = themeRect.minX - w - 4
        if left < freqRect.maxX + 4 { return .zero }
        return NSRect(x: left, y: (headerH - 21) / 2, width: w, height: 21)
    }

    // ------------------------------------------------------------------
    //  采样同步 / 动画
    // ------------------------------------------------------------------
    func tickUI() {
        let snap = sampler.latestSnapshot
        if snap.id != lastSampleId {
            lastSampleId = snap.id
            if snap.ready {
                available[0] = true
                target[0] = snap.cpuPercent
                available[1] = true
                target[1] = snap.ramPercent
                available[2] = snap.diskAvailable
                target[2] = snap.diskPercent
                available[3] = snap.netAvailable
                target[3] = snap.netPercent
                buildDetails(snap)
                for i in 0..<4 {
                    pushHistory(i, available[i] ? min(100, max(0, target[i])) : 0)
                }
            }
            controller?.updateTray(snap)
        }

        for i in 0..<4 {
            let diff = target[i] - shown[i]
            if abs(diff) <= 0.01 { continue }
            if abs(diff) < 0.3 { shown[i] = target[i] } else { shown[i] += diff * 0.28 }
        }
        needsDisplay = true
    }

    private func buildDetails(_ snap: Snapshot) {
        detailText[0] = "\(snap.cpuThreads) 个逻辑处理器"
        detailText[1] = "已用 " + f1(snap.ramUsedGb) + " / " + f1(snap.ramTotalGb) + " GB"
        if snap.diskAvailable {
            detailText[2] = "读 " + f1(snap.diskReadMbps) + " MB/s · 写 "
                + f1(snap.diskWriteMbps) + " MB/s"
        } else {
            detailText[2] = "磁盘统计不可用"
        }
        if snap.netAvailable {
            detailText[3] = "↓ " + f1(snap.netDownMbps) + " Mbps   ↑ "
                + f1(snap.netUpMbps) + " Mbps"
        } else {
            detailText[3] = "无活动网络"
        }
    }

    private func pushHistory(_ idx: Int, _ v: Double) {
        history[idx][histHead[idx]] = v
        histHead[idx] = (histHead[idx] + 1) % historyPoints
        if histCount[idx] < historyPoints { histCount[idx] += 1 }
    }

    private func histAt(_ idx: Int, _ j: Int) -> Double {
        let n = histCount[idx]
        let start = (histHead[idx] - n + historyPoints) % historyPoints
        return history[idx][(start + j) % historyPoints]
    }

    private func clearHistory() {
        for i in 0..<4 {
            histHead[i] = 0
            histCount[i] = 0
            for j in 0..<historyPoints { history[i][j] = 0 }
        }
    }

    // ------------------------------------------------------------------
    //  绘制工具
    // ------------------------------------------------------------------
    private func fillRound(_ rect: NSRect, _ radius: CGFloat, _ color: NSColor) {
        let p = NSBezierPath(roundedRect: rect, xRadius: radius, yRadius: radius)
        color.setFill()
        p.fill()
    }

    private func strokeRound(_ rect: NSRect, _ radius: CGFloat, _ color: NSColor,
                             _ width: CGFloat = 1) {
        let p = NSBezierPath(roundedRect: rect.insetBy(dx: width / 2, dy: width / 2),
                             xRadius: radius, yRadius: radius)
        color.setStroke()
        p.lineWidth = width
        p.stroke()
    }

    private func line(_ a: NSPoint, _ b: NSPoint, _ color: NSColor, _ width: CGFloat = 1) {
        let p = NSBezierPath()
        p.move(to: a)
        p.line(to: b)
        color.setStroke()
        p.lineWidth = width
        p.stroke()
    }

    private enum TextAlign { case left, right, center }

    private func drawText(_ s: String, _ font: NSFont, _ color: NSColor, _ rect: NSRect,
                          align: TextAlign = .left, vCenter: Bool = true) {
        guard !s.isEmpty, rect.width > 1 else { return }
        let para = NSMutableParagraphStyle()
        para.lineBreakMode = .byTruncatingTail
        let attrs: [NSAttributedString.Key: Any] = [
            .font: font, .foregroundColor: color, .paragraphStyle: para
        ]
        let str = s as NSString
        let size = str.size(withAttributes: attrs)
        if size.width <= rect.width + 0.5 {
            var origin = rect.origin
            if vCenter { origin.y = rect.midY - size.height / 2 }
            switch align {
            case .right: origin.x = rect.maxX - size.width
            case .center: origin.x = rect.midX - size.width / 2
            case .left: break
            }
            str.draw(at: origin, withAttributes: attrs)
        } else {
            str.draw(with: rect, options: [.usesLineFragmentOrigin, .truncatesLastVisibleLine],
                     attributes: attrs, context: nil)
        }
    }

    private func drawChevron(_ rect: NSRect, _ color: NSColor, up: Bool) {
        let cx = rect.midX
        let cy = rect.midY
        let apex = cy + (up ? -2 : 2)
        let side = cy + (up ? 2 : -2)
        let p = NSBezierPath()
        p.move(to: NSPoint(x: cx - 4, y: side))
        p.line(to: NSPoint(x: cx, y: apex))
        p.line(to: NSPoint(x: cx + 4, y: side))
        p.lineWidth = 1.6
        p.lineCapStyle = .round
        p.lineJoinStyle = .round
        color.setStroke()
        p.stroke()
    }

    private func drawPinIcon(_ rect: NSRect, _ color: NSColor) {
        let cx = rect.midX
        let cy = rect.midY
        fillRound(NSRect(x: cx - 4, y: cy - 5, width: 8, height: 3), 1.5, color)
        color.setFill()
        NSBezierPath(rect: NSRect(x: cx - 1, y: cy - 2, width: 2, height: 7)).fill()
    }

    private func drawThemeIcon(_ rect: NSRect, _ color: NSColor) {
        let cx = rect.midX
        let cy = rect.midY
        color.setFill()
        NSBezierPath(ovalIn: NSRect(x: cx - 6, y: cy - 5, width: 5, height: 5)).fill()
        NSBezierPath(ovalIn: NSRect(x: cx + 1, y: cy - 5, width: 5, height: 5)).fill()
        NSBezierPath(ovalIn: NSRect(x: cx - 3, y: cy + 1, width: 5, height: 5)).fill()
    }

    private func drawMiniBar(_ x: CGFloat, _ bottom: CGFloat, _ w: CGFloat, _ h: CGFloat,
                             _ color: NSColor) {
        fillRound(NSRect(x: x, y: bottom - h, width: w, height: h), w / 2, color)
    }

    // ------------------------------------------------------------------
    //  主绘制
    // ------------------------------------------------------------------
    override func draw(_ dirtyRect: NSRect) {
        let full = bounds
        let outer = full.insetBy(dx: 0.5, dy: 0.5)

        NSGraphicsContext.saveGraphicsState()
        let clip = NSBezierPath(roundedRect: outer, xRadius: cornerRadius, yRadius: cornerRadius)
        clip.addClip()

        let top = glass ? rgb(252, 254, 255) : rgb(22, 29, 40)
        let bottom = glass ? rgb(219, 232, 246) : rgb(10, 14, 20)
        if let gr = NSGradient(starting: top, ending: bottom) {
            gr.draw(from: NSPoint(x: full.midX, y: full.minY),
                    to: NSPoint(x: full.midX, y: full.maxY), options: [])
        }

        if glass {
            let bloom = NSBezierPath(ovalIn: NSRect(x: -full.width * 0.25,
                                                    y: -full.height * 0.35,
                                                    width: full.width * 1.1,
                                                    height: full.height * 0.8))
            if let bg = NSGradient(colors: [NSColor(white: 1, alpha: 0.33),
                                            NSColor(white: 1, alpha: 0)]) {
                bg.draw(in: bloom, relativeCenterPosition: .zero)
            }
            let tint = NSBezierPath(ovalIn: NSRect(x: full.width * 0.45,
                                                   y: full.height * 0.45,
                                                   width: full.width * 0.9,
                                                   height: full.height * 0.8))
            if let tg = NSGradient(colors: [rgb(120, 190, 255, 0.1),
                                            rgb(120, 190, 255, 0)]) {
                tg.draw(in: tint, relativeCenterPosition: .zero)
            }
        }
        NSGraphicsContext.restoreGraphicsState()

        strokeRound(outer, cornerRadius,
                    glass ? rgb(255, 255, 255, 0.8) : rgb(40, 51, 66))

        let sheen = glass ? rgb(255, 255, 255, 0.92) : rgb(255, 255, 255, 0.06)
        line(NSPoint(x: 24, y: 0.5), NSPoint(x: bounds.width - 24, y: 0.5), sheen)

        drawHeader()

        switch cfg.sizeMode {
        case 0: drawCompactGrid()
        case 2: drawCharts()
        default: drawRows()
        }
        if cfg.sizeMode > 0 { drawFooter() }
    }

    // ------------------------------------------------------------------
    //  头部
    // ------------------------------------------------------------------
    private func drawHeader() {
        let sep = glass ? rgb(70, 105, 145, 0.14) : rgb(255, 255, 255, 0.12)
        line(NSPoint(x: padX, y: headerH - 0.5), NSPoint(x: bounds.width - padX, y: headerH - 0.5),
             sep)

        let logoSize: CGFloat = 18
        let logoRect = NSRect(x: padX, y: (headerH - logoSize) / 2,
                              width: logoSize, height: logoSize)
        fillRound(logoRect, 5, glass ? rgb(255, 255, 255, 0.47) : rgb(30, 40, 55))
        if glass {
            strokeRound(logoRect, 5, rgb(255, 255, 255, 0.67))
        }
        let baseY = logoRect.maxY - 4
        drawMiniBar(logoRect.minX + 4, baseY, 2, 5, metricColor(0))
        drawMiniBar(logoRect.minX + 8, baseY, 2, 9, metricColor(1))
        drawMiniBar(logoRect.minX + 12, baseY, 2, 7, metricColor(2))

        drawFreqSelector()
        drawScaleToggle()

        let themeAlpha: CGFloat = pressedTheme ? 0.13 : (hoverTheme ? 0.09 : (glass ? 0.1 : 0))
        if themeAlpha > 0 {
            fillRound(themeRect, 6, accent.withAlphaComponent(themeAlpha))
        }
        var pinAlpha: CGFloat = cfg.topMost ? 0.16 : (hoverPin ? 0.09 : 0)
        if pressedPin { pinAlpha = min(0.27, pinAlpha + 0.07) }
        if pinAlpha > 0 {
            fillRound(pinRect, 6, accent.withAlphaComponent(pinAlpha))
        }
        if !upRect.isEmpty && (hoverUp || pressedUp) {
            fillRound(upRect, 6, hoverTint.withAlphaComponent(pressedUp ? 0.12 : 0.06))
        }
        if !downRect.isEmpty && (hoverDown || pressedDown) {
            fillRound(downRect, 6, hoverTint.withAlphaComponent(pressedDown ? 0.12 : 0.06))
        }

        drawThemeIcon(themeRect, (hoverTheme || pressedTheme) ? textMain
                        : (glass ? accent : textDim))
        drawPinIcon(pinRect, cfg.topMost ? accent : (hoverPin ? textMain : textDim))

        if !upRect.isEmpty {
            drawChevron(upRect, (hoverUp || pressedUp) ? textMain : textDim, up: true)
        }
        if !downRect.isEmpty {
            drawChevron(downRect, (hoverDown || pressedDown) ? textMain : textDim, up: false)
        }
    }

    private func drawFreqSelector() {
        let r = freqRect
        let alpha: CGFloat = pressedFreq ? 0.12 : (hoverFreq ? 0.06 : 0)
        if alpha > 0 {
            fillRound(r, 6, hoverTint.withAlphaComponent(alpha))
        }
        let c = (hoverFreq || pressedFreq) ? textMain : textDim

        // 刷新弧线图标
        let iconSize: CGFloat = 11
        let iconRect = NSRect(x: r.minX + 3, y: r.minY + (r.height - iconSize) / 2,
                              width: iconSize, height: iconSize)
        let arc = NSBezierPath()
        arc.appendArc(withCenter: NSPoint(x: iconRect.midX, y: iconRect.midY),
                      radius: iconSize / 2 - 1,
                      startAngle: -60, endAngle: 240, clockwise: false)
        arc.lineWidth = 1.1
        c.setStroke()
        arc.stroke()

        let caretW: CGFloat = 11
        let caretRect = NSRect(x: r.maxX - caretW - 1, y: r.minY, width: caretW, height: r.height)
        let cx = caretRect.midX
        let cy = caretRect.midY
        let tri = NSBezierPath()
        tri.move(to: NSPoint(x: cx - 3, y: cy - 1))
        tri.line(to: NSPoint(x: cx + 3, y: cy - 1))
        tri.line(to: NSPoint(x: cx, y: cy + 2))
        tri.close()
        c.setFill()
        tri.fill()

        let textRect = NSRect(x: iconRect.maxX + 2, y: r.minY,
                              width: max(0, caretRect.minX - iconRect.maxX - 4),
                              height: r.height)
        drawText(freqLabel, fFreq, c, textRect, align: .left, vCenter: true)
    }

    private func drawScaleToggle() {
        let r = scaleRect
        guard !r.isEmpty else { return }
        let on = cfg.chartFixed
        let alpha: CGFloat = pressedScale ? 0.13 : (hoverScale ? 0.09 : (on ? 0.13 : 0))
        if alpha > 0 {
            fillRound(r, 6, (on ? accent : hoverTint).withAlphaComponent(alpha))
        }
        let c = on ? accent : ((hoverScale || pressedScale) ? textMain : textDim)
        drawText("100%", fFreq, c, r, align: .center, vCenter: true)
    }

    // ------------------------------------------------------------------
    //  标准档：进度条
    // ------------------------------------------------------------------
    private func drawRows() {
        var y = headerH + 2
        for i in 0..<4 {
            let lineY = y + 6
            let barY = lineY + lineHeight + 4

            let capsuleH = min(12, lineHeight - 4)
            fillRound(NSRect(x: padX, y: lineY + (lineHeight - capsuleH) / 2,
                             width: 3, height: capsuleH), 1.5,
                      metricColor(i).withAlphaComponent(0.74))

            let textX = padX + 10
            let inner = bounds.width - padX * 2
            let labelW = inner - 10 - 52
            drawText(Self.metricNames[i], fLabel, textMain,
                     NSRect(x: textX, y: lineY, width: labelW, height: lineHeight))

            let hasValue = available[i]
            let pctText = hasValue ? pct(shown[i]) : "—"
            let pctColor = !hasValue ? textFaint
                : (shown[i] >= 90 ? warnColor : metricColor(i))
            drawText(pctText, fPct, pctColor,
                     NSRect(x: padX, y: lineY, width: inner, height: lineHeight),
                     align: .right)

            let barH: CGFloat = 5
            let trackRect = NSRect(x: padX, y: barY, width: inner, height: barH)
            fillRound(trackRect, barH / 2, trackColor)

            let value = hasValue ? min(100, max(0, shown[i])) : 0
            var fillW = (inner * CGFloat(value) / 100).rounded()
            if fillW > 0 {
                fillW = max(barH, min(inner, fillW))
                let fillColor = hasValue && shown[i] >= 90 ? warnColor : metricColor(i)
                let light = fillColor.blended(withFraction: glass ? 0.24 : 0.34,
                                              of: .white) ?? fillColor
                let fillRect = NSRect(x: padX, y: barY, width: fillW, height: barH)
                let path = NSBezierPath(roundedRect: fillRect,
                                        xRadius: barH / 2, yRadius: barH / 2)
                NSGraphicsContext.saveGraphicsState()
                path.addClip()
                if let gr = NSGradient(starting: light, ending: fillColor) {
                    gr.draw(from: NSPoint(x: fillRect.midX, y: fillRect.minY),
                            to: NSPoint(x: fillRect.midX, y: fillRect.maxY), options: [])
                }
                NSGraphicsContext.restoreGraphicsState()
            }

            let detailY = barY + barH + 3
            drawText(detailText[i], fDetail, textDim,
                     NSRect(x: textX, y: detailY, width: inner - 10,
                            height: detailLineHeight + 2), vCenter: false)

            y += rowHeight
        }
    }

    // ------------------------------------------------------------------
    //  紧凑档：2×2 瓷砖
    // ------------------------------------------------------------------
    private func drawCompactGrid() {
        let inner = bounds.width - padX * 2
        let cellW = (inner - tileGap) / 2
        let top = headerH + 4
        for i in 0..<4 {
            let cell = NSRect(x: padX + CGFloat(i % 2) * (cellW + tileGap),
                              y: top + CGFloat(i / 2) * (tileH + tileGap),
                              width: cellW, height: tileH)
            drawTile(cell, i)
        }
    }

    private func drawTile(_ cell: NSRect, _ idx: Int) {
        fillRound(cell, 10, glass ? rgb(255, 255, 255, 0.21) : rgb(255, 255, 255, 0.05))
        if glass {
            strokeRound(cell, 10, rgb(255, 255, 255, 0.43))
        }

        let x = cell.minX + 11
        let lineY = cell.minY + 7
        let labelH = lineHeightOf(fLabel)

        let capsuleH = min(11, labelH - 4)
        fillRound(NSRect(x: x, y: lineY + (labelH - capsuleH) / 2,
                         width: 3, height: capsuleH), 1.5,
                  metricColor(idx).withAlphaComponent(0.74))

        drawText(Self.metricNames[idx], fLabel, textMain,
                 NSRect(x: x + 8, y: lineY, width: cell.width - 19, height: labelH))

        let hasValue = available[idx]
        let pctText = hasValue ? pct(shown[idx]) : "—"
        let pctColor = !hasValue ? textFaint
            : (shown[idx] >= 90 ? warnColor : metricColor(idx))
        let valueY = lineY + labelH + 1
        drawText(pctText, fTileValue, pctColor,
                 NSRect(x: x - 1, y: valueY, width: cell.width - 19,
                        height: cell.maxY - 5 - valueY))
    }

    // ------------------------------------------------------------------
    //  统计图档：折线走势
    // ------------------------------------------------------------------
    private func drawCharts() {
        let inner = bounds.width - padX * 2
        var y = headerH + 2
        for i in 0..<4 {
            let lineY = y + 4
            let capsuleH = min(12, lineHeight - 4)
            fillRound(NSRect(x: padX, y: lineY + (lineHeight - capsuleH) / 2,
                             width: 3, height: capsuleH), 1.5,
                      metricColor(i).withAlphaComponent(0.74))

            let textX = padX + 10
            let labelW = inner - 10 - 52
            drawText(Self.metricNames[i], fLabel, textMain,
                     NSRect(x: textX, y: lineY, width: labelW, height: lineHeight))

            let detailX = textX + textWidth(Self.metricNames[i], fLabel) + 6
            let detailW = padX + inner - 52 - detailX
            if detailW > 20 {
                drawText(detailText[i], fDetail, textDim,
                         NSRect(x: detailX, y: lineY, width: detailW, height: lineHeight))
            }

            let hasValue = available[i]
            let pctText = hasValue ? pct(shown[i]) : "—"
            let pctColor = !hasValue ? textFaint
                : (shown[i] >= 90 ? warnColor : metricColor(i))
            drawText(pctText, fPct, pctColor,
                     NSRect(x: padX, y: lineY, width: inner, height: lineHeight),
                     align: .right)

            let chartRect = NSRect(x: padX, y: lineY + lineHeight + 2,
                                   width: inner, height: chartH)
            drawChart(i, chartRect)

            y += chartRowHeight
        }
    }

    private func drawChart(_ idx: Int, _ rect: NSRect) {
        let hot = available[idx] && shown[idx] >= 90
        let color = hot ? warnColor : metricColor(idx)

        fillRound(rect, 6, glass ? rgb(255, 255, 255, 0.16) : rgb(255, 255, 255, 0.05))
        strokeRound(rect, 6, color.withAlphaComponent(glass ? 0.35 : 0.29))

        let grid = trackColor.withAlphaComponent(glass ? 0.09 : 0.06)
        for k in 1...3 {
            let gy = rect.minY + rect.height * CGFloat(k) / 4
            line(NSPoint(x: rect.minX + 4, y: gy), NSPoint(x: rect.maxX - 4, y: gy), grid)
        }

        let count = histCount[idx]
        if count < 2 { return }

        var peak = 0.0
        for j in 0..<count {
            let v = histAt(idx, j)
            if v > peak { peak = v }
        }
        var ymax: Double
        if cfg.chartFixed {
            ymax = 100
        } else {
            ymax = ceil(max(peak, 1.0) / 10.0) * 10.0
            if ymax < 10 { ymax = 10 }
            if ymax > 100 { ymax = 100 }
        }

        let inset: CGFloat = 3
        let plotH = rect.height - inset * 2
        let baseY = rect.maxY - inset
        let step = (rect.width - 8) / CGFloat(historyPoints - 1)
        let x0 = rect.maxX - 4 - step * CGFloat(count - 1)

        var pts = [NSPoint](repeating: .zero, count: count)
        for j in 0..<count {
            let v = min(ymax, max(0, histAt(idx, j)))
            pts[j] = NSPoint(x: x0 + step * CGFloat(j),
                             y: baseY - CGFloat(v / ymax) * plotH)
        }

        let fillPath = NSBezierPath()
        fillPath.move(to: pts[0])
        for j in 1..<count { fillPath.line(to: pts[j]) }
        fillPath.line(to: NSPoint(x: pts[count - 1].x, y: baseY))
        fillPath.line(to: NSPoint(x: pts[0].x, y: baseY))
        fillPath.close()
        NSGraphicsContext.saveGraphicsState()
        fillPath.addClip()
        if let gr = NSGradient(colors: [color.withAlphaComponent(glass ? 0.2 : 0.26),
                                        color.withAlphaComponent(0)]) {
            gr.draw(from: NSPoint(x: rect.midX, y: rect.minY + inset),
                    to: NSPoint(x: rect.midX, y: rect.maxY), options: [])
        }
        NSGraphicsContext.restoreGraphicsState()

        let linePath = NSBezierPath()
        linePath.move(to: pts[0])
        for j in 1..<count { linePath.line(to: pts[j]) }
        linePath.lineWidth = 1.6
        linePath.lineJoinStyle = .round
        linePath.lineCapStyle = .round
        color.setStroke()
        linePath.stroke()

        let head = pts[count - 1]
        color.setFill()
        NSBezierPath(ovalIn: NSRect(x: head.x - 2, y: head.y - 2,
                                    width: 4, height: 4)).fill()
    }

    // ------------------------------------------------------------------
    //  页脚
    // ------------------------------------------------------------------
    private func drawFooter() {
        let footerY = bounds.height - footerH
        let lineColor = glass ? rgb(70, 105, 145, 0.12) : rgb(255, 255, 255, 0.09)
        line(NSPoint(x: padX, y: footerY + 0.5),
             NSPoint(x: bounds.width - padX, y: footerY + 0.5), lineColor)

        let text = chipShort.isEmpty ? "系统性能监控" : "CPU " + chipShort
        drawText(text, fFooter, textFaint,
                 NSRect(x: padX, y: footerY, width: bounds.width - padX * 2 - 48,
                        height: footerH))

        let liveW: CGFloat = 30
        let liveRect = NSRect(x: bounds.width - padX - liveW, y: footerY,
                              width: liveW, height: footerH)
        liveColor.setFill()
        NSBezierPath(ovalIn: NSRect(x: liveRect.minX - 8,
                                    y: footerY + footerH / 2 - 2,
                                    width: 4, height: 4)).fill()
        drawText("LIVE", fLive, liveColor, liveRect, align: .right)
    }

    // ------------------------------------------------------------------
    //  格式化
    // ------------------------------------------------------------------
    private func pct(_ v: Double) -> String {
        return String(format: "%.0f%%", v)
    }
    private func f1(_ v: Double) -> String {
        return String(format: "%.1f", v)
    }

    // ------------------------------------------------------------------
    //  动作
    // ------------------------------------------------------------------
    func applyMode(_ mode: Int) {
        let m = max(0, min(2, mode))
        if cfg.sizeMode == m {
            needsDisplay = true
            return
        }
        cfg.sizeMode = m
        let size = measureSize(m)
        if let win = window {
            let screen = win.screen ?? NSScreen.main
            if let vf = screen?.visibleFrame {
                var x = win.frame.origin.x
                var y = win.frame.origin.y
                x = max(vf.minX, min(x, vf.maxX - size.width))
                y = max(vf.minY, min(y, vf.maxY - size.height))
                cfg.positioned = true
                cfg.x = x
                cfg.y = y
                win.setFrame(NSRect(x: x, y: y, width: size.width, height: size.height),
                             display: true)
            }
        }
        cfg.save()
        needsDisplay = true
    }

    func toggleTheme() {
        cfg.themeMode = glass ? 0 : 1
        window?.alphaValue = cfg.themeMode == 1 ? 0.82 : 1.0
        cfg.save()
        needsDisplay = true
    }

    func toggleTopMost() {
        cfg.topMost = !cfg.topMost
        window?.level = cfg.topMost ? .floating : .normal
        if cfg.topMost { window?.orderFrontRegardless() }
        cfg.save()
        needsDisplay = true
    }

    func toggleChartFixed() {
        cfg.chartFixed = !cfg.chartFixed
        cfg.save()
        needsDisplay = true
    }

    func setUpdateMs(_ ms: Int) {
        if ms == cfg.updateMs { return }
        cfg.updateMs = ms
        sampler.intervalMs = ms
        clearHistory()
        cfg.save()
        needsDisplay = true
    }

    func resetPosition() {
        guard let win = window, let vf = (NSScreen.main?.visibleFrame) else { return }
        let size = win.frame.size
        let x = vf.minX + 16
        let y = vf.maxY - size.height - 16
        cfg.positioned = true
        cfg.x = x
        cfg.y = y
        win.setFrameOrigin(NSPoint(x: x, y: y))
        cfg.save()
    }

    func toggleVisible() {
        guard let win = window else { return }
        if win.isVisible {
            win.orderOut(nil)
        } else {
            win.orderFrontRegardless()
            needsDisplay = true
        }
    }

    // ------------------------------------------------------------------
    //  菜单
    // ------------------------------------------------------------------
    func populateMenu(_ menu: NSMenu) {
        let visible = window?.isVisible ?? false
        menu.addItem(makeItem(visible ? "隐藏监控" : "显示监控",
                              #selector(actToggleVisible)))
        menu.addItem(.separator())

        let modeItem = NSMenuItem(title: "显示模式", action: nil, keyEquivalent: "")
        let sub = NSMenu()
        let titles = ["紧凑（2×2）", "标准（进度条）", "统计图（折线）"]
        for (i, t) in titles.enumerated() {
            let it = makeItem(t, #selector(actSetMode(_:)))
            it.tag = i
            it.state = cfg.sizeMode == i ? .on : .off
            sub.addItem(it)
        }
        modeItem.submenu = sub
        menu.addItem(modeItem)

        let top = makeItem("始终置顶", #selector(actToggleTopMost))
        top.state = cfg.topMost ? .on : .off
        menu.addItem(top)

        menu.addItem(.separator())
        menu.addItem(makeItem("重置到屏幕左上角", #selector(actResetPosition)))
        menu.addItem(.separator())
        menu.addItem(makeItem("退出", #selector(actQuit)))
    }

    private func makeItem(_ title: String, _ action: Selector) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: "")
        item.target = self
        return item
    }

    @objc private func actToggleVisible() { toggleVisible() }
    @objc private func actSetMode(_ sender: NSMenuItem) { applyMode(sender.tag) }
    @objc private func actToggleTopMost() { toggleTopMost() }
    @objc private func actResetPosition() { resetPosition() }
    @objc private func actQuit() { NSApp.terminate(nil) }
    @objc private func actSetFreq(_ sender: NSMenuItem) { setUpdateMs(sender.tag) }

    private func showFreqMenu() {
        let menu = NSMenu()
        let labels = ["0.5 秒", "1 秒", "2 秒", "5 秒"]
        let values = [500, 1000, 2000, 5000]
        for (i, label) in labels.enumerated() {
            let it = makeItem(label, #selector(actSetFreq(_:)))
            it.tag = values[i]
            it.state = cfg.updateMs == values[i] ? .on : .off
            menu.addItem(it)
        }
        let r = freqRect
        menu.popUp(positioning: nil,
                   at: NSPoint(x: r.minX - 4, y: r.maxY + 2), in: self)
    }

    func showContextMenu(_ event: NSEvent) {
        let menu = NSMenu()
        populateMenu(menu)
        let p = convert(event.locationInWindow, from: nil)
        menu.popUp(positioning: nil, at: p, in: self)
    }

    // ------------------------------------------------------------------
    //  鼠标交互
    // ------------------------------------------------------------------
    override func mouseDown(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        dragStartScreen = NSEvent.mouseLocation
        if let win = window { dragStartOrigin = win.frame.origin }
        dragMoved = false

        if themeRect.contains(p) { pressedTheme = true }
        else if pinRect.contains(p) { pressedPin = true }
        else if freqRect.contains(p) { pressedFreq = true }
        else if !upRect.isEmpty && upRect.contains(p) { pressedUp = true }
        else if !downRect.isEmpty && downRect.contains(p) { pressedDown = true }
        else if !scaleRect.isEmpty && scaleRect.contains(p) { pressedScale = true }
        else { dragging = true }
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        guard dragging, let win = window else { return }
        let now = NSEvent.mouseLocation
        let dx = now.x - dragStartScreen.x
        let dy = now.y - dragStartScreen.y
        if abs(dx) > 2 || abs(dy) > 2 { dragMoved = true }
        win.setFrameOrigin(NSPoint(x: dragStartOrigin.x + dx, y: dragStartOrigin.y + dy))
    }

    override func mouseUp(with event: NSEvent) {
        let p = convert(event.locationInWindow, from: nil)
        if pressedTheme {
            pressedTheme = false
            if themeRect.contains(p) { toggleTheme() }
        } else if pressedPin {
            pressedPin = false
            if pinRect.contains(p) { toggleTopMost() }
        } else if pressedFreq {
            pressedFreq = false
            if freqRect.contains(p) { showFreqMenu() }
        } else if pressedUp {
            pressedUp = false
            if upRect.contains(p) { applyMode(cfg.sizeMode - 1) }
        } else if pressedDown {
            pressedDown = false
            if downRect.contains(p) { applyMode(cfg.sizeMode + 1) }
        } else if pressedScale {
            pressedScale = false
            if scaleRect.contains(p) { toggleChartFixed() }
        } else if dragging {
            dragging = false
            if dragMoved, let win = window {
                cfg.positioned = true
                cfg.x = win.frame.origin.x
                cfg.y = win.frame.origin.y
                cfg.save()
            }
        }
        needsDisplay = true
    }

    override func rightMouseDown(with event: NSEvent) {
        showContextMenu(event)
    }

    private func updateHover(_ p: NSPoint) {
        let ht = themeRect.contains(p)
        let hp = pinRect.contains(p)
        let hf = freqRect.contains(p)
        let hu = !upRect.isEmpty && upRect.contains(p)
        let hd = !downRect.isEmpty && downRect.contains(p)
        let hs = !scaleRect.isEmpty && scaleRect.contains(p)
        if ht != hoverTheme || hp != hoverPin || hf != hoverFreq
            || hu != hoverUp || hd != hoverDown || hs != hoverScale {
            hoverTheme = ht
            hoverPin = hp
            hoverFreq = hf
            hoverUp = hu
            hoverDown = hd
            hoverScale = hs
            needsDisplay = true
        }
        if ht || hp || hf || hu || hd || hs {
            NSCursor.pointingHand.set()
        } else {
            NSCursor.arrow.set()
        }
    }

    override func mouseMoved(with event: NSEvent) {
        updateHover(convert(event.locationInWindow, from: nil))
    }

    override func mouseExited(with event: NSEvent) {
        if !dragging {
            hoverTheme = false
            hoverPin = false
            hoverFreq = false
            hoverUp = false
            hoverDown = false
            hoverScale = false
            pressedTheme = false
            pressedPin = false
            pressedFreq = false
            pressedUp = false
            pressedDown = false
            pressedScale = false
            NSCursor.arrow.set()
            needsDisplay = true
        }
    }
}

// ---------------------------------------------------------------------------
//  无边框面板：不抢占其他应用的键盘焦点
// ---------------------------------------------------------------------------
final class OverlayPanel: NSPanel {
    override var canBecomeKey: Bool { return true }
    override var canBecomeMain: Bool { return false }
}
