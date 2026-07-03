# Monte Carlo Simulation for Radiation Therapy

A GPU-accelerated Monte Carlo simulation application for computing depth-dose curves in radiation therapy, built with F# and Avalonia UI.

## Features

- **GPU-Accelerated Simulation**: Uses ILGPU for high-performance Monte Carlo particle transport on NVIDIA/AMD GPUs
- **Interactive UI**: Modern dark-themed interface with real-time progress tracking
- **Multiple Photon Energies**: Support for Varian linear accelerator energies (6MV, 10MV, 15MV, 18MV)
- **Field Size Adjustment**: Adjustable field size from 2x2 to 40x40 cm
- **Depth Dose Curve Visualization**: Custom GraphControl with axis labels and logarithmic/linear scale toggle
- **Print Reports**: Generate professional reports with text and graphs
- **ScottPlot Integration**: Heatmap visualization for testing and analysis

## Requirements

- .NET 10.0 SDK or later
- NVIDIA GPU with CUDA support (recommended) or AMD GPU
- Windows 10/11

## Building

```bash
dotnet restore
dotnet build
```

## Running

```bash
dotnet run
```

## Project Structure

```
MonteCarloCurrent/
├── Program.fs              # Main application with UI and simulation
├── MonteCarlo.fsproj       # Project configuration
├── varian_*_spectrum.txt   # Spectrum data files for different energies
├── Inspector/              # Assembly inspection utility
└── bin/                    # Build output
```

## Technical Details

### Monte Carlo Simulation

The simulation tracks photon particles through a water phantom using:
- **Spectrum Data**: Energy-dependent photon spectra from Varian linacs
- **Physics Models**: Compton scattering, photoelectric effect
- **GPU Acceleration**: Parallel particle tracking on GPU via ILGPU

### Depth Dose Curve

The depth-dose curve shows:
- **X-axis**: Depth in water phantom (cm)
- **Y-axis**: Relative dose (%)
- **Features**: d_max (peak depth), D10 (dose at 10cm), D20 (dose at 20cm)

### Energy Dependencies

| Energy | d_max (cm) | D10 (% of peak) |
|--------|------------|-----------------|
| 6MV    | ~1.5       | ~85-95%         |
| 10MV   | ~2.5       | ~90-98%         |
| 15MV   | ~3.0       | ~92-99%         |
| 18MV   | ~3.3       | ~93-99%         |

*Values vary with field size*

## Configuration

### Simulation Parameters

- **Number of Particles**: 1M, 10M, or 100M (default: 10M)
- **Field Size**: 2-40 cm (adjustable via slider)
- **SSD**: Source-to-skin distance (default: 100 cm)
- **Slab Depth**: Maximum penetration depth (default: 30 cm)
- **Bin Width**: Depth bin size for histogram (default: 0.5 cm)

## Printing

The application includes a print function that generates a PDF report containing:
- Simulation parameters (energy, field size, particles)
- Device information
- Summary metrics (d_max, D10, D20)
- Depth-dose curve plot

## Troubleshooting

### GPU Not Detected

If you see "GPU device not found" errors:
1. Verify CUDA drivers are installed (for NVIDIA)
2. Check ILGPU supports your GPU architecture
3. Run with `--device 0` to specify GPU

### Large File Warnings

The Inspector directory contains build artifacts. To reduce repository size:
```bash
git rm -r --cached Inspector/bin Inspector/obj
```

## Development

### Adding New Energies

1. Add spectrum data file (format: energy_keV dose_fraction)
2. Update `energyOptions` array in Program.fs
3. Update spectrum file selection logic

### Custom Graph Control

The `GraphControl` type (WPF-based) provides:
- Automatic axis scaling
- Logarithmic/linear x-axis toggle
- Print support with DGV (Graphics Device Interface)

## License

Private project - All rights reserved.

## Author

Sk Kirkpatrick

---

**Note**: This is a research/educational tool. Clinical use requires validation and regulatory approval.
