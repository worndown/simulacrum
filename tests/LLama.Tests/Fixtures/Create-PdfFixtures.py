"""Recreate the PDF fixtures with reportlab, pypdf, and Pillow."""
from argparse import ArgumentParser
from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont
from pypdf import PdfReader, PdfWriter
from reportlab.pdfgen.canvas import Canvas
from reportlab.lib.utils import ImageReader

parser = ArgumentParser(description=__doc__)
parser.add_argument("--font", type=Path, required=True, help="Path to a bold TrueType font for the scanned page")
args = parser.parse_args()
if not args.font.is_file():
    parser.error(f"font file does not exist: {args.font}")
font = ImageFont.truetype(str(args.font), 68)

root = Path(__file__).parent
buffer = BytesIO()
canvas = Canvas(buffer, pagesize=(360, 288), invariant=1, pageCompression=1)
canvas.setTitle("LLama PDF preparation fixture")
canvas.setFont("Helvetica-Bold", 18)
canvas.drawString(28, 240, "Delivery details")
canvas.setFont("Helvetica", 14)
canvas.drawString(28, 196, "The delivery city is Seattle.")
canvas.drawString(28, 170, "The arrival day is Tuesday.")
canvas.showPage()

# Only a bitmap is embedded: there is no PDF text layer on this scanned page.
scan = Image.new("RGB", (900, 720), "white")
draw = ImageDraw.Draw(scan)
draw.text((90, 180), "ACCESS CODE", font=font, fill="black")
draw.text((90, 300), "ORCHID 742", font=font, fill="black")
canvas.drawImage(ImageReader(scan), 0, 0, width=360, height=288)
canvas.showPage()

canvas.setFont("Helvetica-Bold", 18)
canvas.drawString(28, 250, "Fruit sales")
canvas.setStrokeColorRGB(0, 0, 0)
canvas.line(40, 60, 325, 60)
for x, height, label, color in [
    (60, 70, "Apples", (0.9, 0.1, 0.1)),
    (150, 150, "Bananas", (0.1, 0.25, 0.9)),
    (240, 105, "Cherries", (0.1, 0.65, 0.15)),
]:
    canvas.setFillColorRGB(*color)
    canvas.rect(x, 60, 50, height, fill=1, stroke=0)
    canvas.setFillColorRGB(0, 0, 0)
    canvas.setFont("Helvetica", 14)
    canvas.drawCentredString(x + 25, 38, label)
canvas.showPage()

canvas.setPageSize((288, 144))
canvas.setFillColorRGB(1, 0, 0)
canvas.rect(20, 42, 60, 60, fill=1, stroke=0)
canvas.setFillColorRGB(0, 0, 1)
canvas.circle(230, 72, 30, fill=1, stroke=0)
canvas.showPage()
canvas.setPageSize((72, 72))
canvas.showPage()
canvas.save()

reader = PdfReader(buffer)
reader.pages[3].rotate(90)
writer = PdfWriter()
writer.append(reader)
writer.write(root / "pdf-pages.pdf")
for name, password in [("pdf-encrypted.pdf", "fixture-secret"), ("pdf-encrypted-empty.pdf", "")]:
    encrypted = PdfWriter()
    encrypted.add_page(reader.pages[0])
    encrypted.encrypt(password, owner_password="fixture-owner", algorithm="RC4-128")
    encrypted.write(root / name)
