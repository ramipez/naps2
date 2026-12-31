using System.Threading;
﻿using NAPS2.ImportExport;
using NAPS2.ImportExport.Documents;
using NAPS2.ImportExport.Email;
using NAPS2.Images.Bitwise;
using NAPS2.Lib.Tests.Automation;
using NAPS2.Lib.Tests.ImportExport.Documents;
using NAPS2.Ocr;
using NAPS2.Pdf;
using NAPS2.Sdk.Tests;
using NAPS2.Sdk.Tests.Asserts;
using NSubstitute;
using Xunit;
using ZXing;
using ZXing.Common;

namespace NAPS2.Lib.Tests.Pdf;

public class SavePdfOperationTests : ContextualTests
{
    private static readonly DateTime TestDate = new(2024, 3, 7, 21, 5, 2);

    private readonly IOverwritePrompt _overwritePrompt;
    private readonly PdfExporter _pdfExporter;
    private readonly NameManager _nameManager;

    public SavePdfOperationTests()
    {
        _overwritePrompt = Substitute.For<IOverwritePrompt>();
        _pdfExporter = new PdfExporter(ScanningContext);
        _nameManager = new NameManager();
    }

    private SavePdfOperation CreateOperation() => new(_pdfExporter, _overwritePrompt, _nameManager);

    private bool Start(SavePdfOperation op, string fileName, ICollection<ProcessedImage> images,
        PdfSettings pdfSettings = null, OcrParams ocrParams = null, EmailMessage emailMessage = null,
        OverwriteMode overwriteMode = OverwriteMode.Prompt, int? batchCount = null, int? batchIndex = null)
    {
        return op.Start(fileName, images, pdfSettings ?? new PdfSettings(), ocrParams ?? OcrParams.Empty,
            emailMessage, new SaveParams
            {
                OverwriteMode = overwriteMode,
                BatchCount = batchCount,
                BatchIndex = batchIndex,
                DateTime = TestDate
            });
    }

    private async Task<bool> Save(string fileName, ICollection<ProcessedImage> images,
        PdfSettings pdfSettings = null, OverwriteMode overwriteMode = OverwriteMode.Prompt, int? batchCount = null,
        int? batchIndex = null)
    {
        var op = CreateOperation();
        if (!Start(op, fileName, images, pdfSettings, overwriteMode: overwriteMode, batchCount: batchCount,
                batchIndex: batchIndex))
        {
            return false;
        }
        return await op.Success;
    }

    [Fact]
    public async Task SingleFile()
    {
        var op = CreateOperation();
        Assert.True(Start(op, P("test.pdf"), CreateScannedImages(ImageResources.dog, ImageResources.dog_gray)));
        Assert.True(await op.Success);

        Assert.Equal(P("test.pdf"), op.FirstFileSaved);
        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog, ImageResources.dog_gray);
        Assert.Single(Folder.GetFiles());
    }

    [Fact]
    public async Task SingleFileWithoutJbig2()
    {
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog_bw),
            new PdfSettings { Compression = new PdfCompression { AllowJbig2 = false } }));

        PdfAsserts.AssertImageFilter(P("test.pdf"), 0, "CCITTFaxDecode");
    }

    [Fact]
    public async Task DatePlaceholders()
    {
        Assert.True(await Save(P("test_$(YYYY)-$(MM)-$(DD)_$(hh)_$(mm)_$(ss).pdf"),
            CreateScannedImages(ImageResources.dog)));

        PdfAsserts.AssertImages(P("test_2024-03-07_21_05_02.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task NumberPlaceholder_SkipsExisting()
    {
        File.WriteAllText(P("test1.pdf"), "blah");

        Assert.True(await Save(P("test$(n).pdf"), CreateScannedImages(ImageResources.dog)));

        Assert.Equal("blah", File.ReadAllText(P("test1.pdf")));
        PdfAsserts.AssertImages(P("test2.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Existing_PromptYes()
    {
        File.WriteAllText(P("test.pdf"), "blah");
        _overwritePrompt.ConfirmOverwrite(P("test.pdf"), false).Returns(OverwriteResponse.Overwrite);

        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog)));

        _overwritePrompt.Received().ConfirmOverwrite(P("test.pdf"), false);
        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog);
    }

    [Fact]
    public void Existing_PromptNo()
    {
        File.WriteAllText(P("test.pdf"), "blah");
        _overwritePrompt.ConfirmOverwrite(P("test.pdf"), false).Returns(OverwriteResponse.Skip);

        Assert.False(Start(CreateOperation(), P("test.pdf"), CreateScannedImages(ImageResources.dog)));

        Assert.Equal("blah", File.ReadAllText(P("test.pdf")));
    }

    [Fact]
    public async Task Existing_AlreadyConfirmed()
    {
        // e.g. the user already confirmed overwriting in the save dialog
        File.WriteAllText(P("test.pdf"), "blah");

        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Confirmed));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Existing_Confirmed_NumberPlaceholder()
    {
        // Confirming only skips the prompt; auto-numbered files still skip existing files
        File.WriteAllText(P("test1.pdf"), "blah");

        Assert.True(await Save(P("test$(n).pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Confirmed));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        Assert.Equal("blah", File.ReadAllText(P("test1.pdf")));
        PdfAsserts.AssertImages(P("test2.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Existing_Never()
    {
        File.WriteAllText(P("test.pdf"), "blah");

        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Never));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        Assert.Equal("blah", File.ReadAllText(P("test.pdf")));
        PdfAsserts.AssertImages(P("test.1.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Existing_Force()
    {
        File.WriteAllText(P("test.pdf"), "blah");

        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Force));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Existing_Force_NumberPlaceholder()
    {
        File.WriteAllText(P("test1.pdf"), "blah");

        Assert.True(await Save(P("test$(n).pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Force));

        PdfAsserts.AssertImages(P("test1.pdf"), ImageResources.dog);
        Assert.Single(Folder.GetFiles());
    }

    [Fact]
    public async Task Force_BatchIndex()
    {
        File.WriteAllText(P("test1.pdf"), "blah");
        File.WriteAllText(P("test2.pdf"), "blah");

        Assert.True(await Save(P("test$(n).pdf"), CreateScannedImages(ImageResources.dog),
            overwriteMode: OverwriteMode.Force, batchCount: 2, batchIndex: 0));
        Assert.True(await Save(P("test$(n).pdf"), CreateScannedImages(ImageResources.dog_gray),
            overwriteMode: OverwriteMode.Force, batchCount: 2, batchIndex: 1));

        PdfAsserts.AssertImages(P("test1.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test2.pdf"), ImageResources.dog_gray);
        Assert.Equal(2, Folder.GetFiles().Length);
    }

    [Fact]
    public async Task BatchCount_SingleFileIsNumbered()
    {
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog), batchCount: 2));
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog_gray), batchCount: 2));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        PdfAsserts.AssertImages(P("test.1.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test.2.pdf"), ImageResources.dog_gray);
        Assert.Equal(2, Folder.GetFiles().Length);
    }

    [Fact]
    public async Task BatchCount_PadsDigits()
    {
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog), batchCount: 10));

        PdfAsserts.AssertImages(P("test.01.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task SinglePagePdfs()
    {
        var op = CreateOperation();
        Assert.True(Start(op, P("test.pdf"), CreateScannedImages(ImageResources.dog, ImageResources.dog_gray),
            new PdfSettings { SinglePagePdfs = true }));
        Assert.True(await op.Success);

        Assert.Equal(P("test.1.pdf"), op.FirstFileSaved);
        PdfAsserts.AssertImages(P("test.1.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test.2.pdf"), ImageResources.dog_gray);
        Assert.Equal(2, Folder.GetFiles().Length);
    }

    [Fact]
    public async Task SinglePagePdfs_NumberPlaceholder()
    {
        Assert.True(await Save(P("test$(nn).pdf"), CreateScannedImages(ImageResources.dog, ImageResources.dog_gray),
            new PdfSettings { SinglePagePdfs = true }));

        PdfAsserts.AssertImages(P("test01.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test02.pdf"), ImageResources.dog_gray);
        Assert.Equal(2, Folder.GetFiles().Length);
    }

    [Fact]
    public async Task SinglePagePdfs_SkipsExisting()
    {
        File.WriteAllText(P("test.1.pdf"), "blah");

        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog, ImageResources.dog_gray),
            new PdfSettings { SinglePagePdfs = true }));

        _overwritePrompt.DidNotReceiveWithAnyArgs().ConfirmOverwrite(default!, default);
        Assert.Equal("blah", File.ReadAllText(P("test.1.pdf")));
        PdfAsserts.AssertImages(P("test.2.pdf"), ImageResources.dog);
        PdfAsserts.AssertImages(P("test.3.pdf"), ImageResources.dog_gray);
    }

    [Fact]
    public async Task SinglePagePdfs_OneImage()
    {
        // With only one page there's no need to number the file
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog),
            new PdfSettings { SinglePagePdfs = true }));

        PdfAsserts.AssertImages(P("test.pdf"), ImageResources.dog);
        Assert.Single(Folder.GetFiles());
    }

    [Fact]
    public async Task MetadataPlaceholders()
    {
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog), new PdfSettings
        {
            Metadata = new PdfMetadata
            {
                Author = "author $(YYYY)",
                Creator = "creator $(MM)",
                Keywords = "keywords $(DD)",
                Subject = "subject $(hh)",
                Title = "title $(mm)"
            }
        }));

        PdfAsserts.AssertMetadata(new PdfMetadata
        {
            Author = "author 2024",
            Creator = "creator 03",
            Keywords = "keywords 07",
            Subject = "subject 21",
            Title = "title 05"
        }, P("test.pdf"));
    }

    [Fact]
    public async Task SinglePagePdfs_MetadataNotNumbered()
    {
        Assert.True(await Save(P("test.pdf"), CreateScannedImages(ImageResources.dog, ImageResources.dog_gray),
            new PdfSettings
            {
                SinglePagePdfs = true,
                Metadata = new PdfMetadata { Title = "title", Creator = "creator", Keywords = "" }
            }));

        var expected = new PdfMetadata { Title = "title", Creator = "creator", Keywords = "" };
        PdfAsserts.AssertMetadata(expected, P("test.1.pdf"));
        PdfAsserts.AssertMetadata(expected, P("test.2.pdf"));
    }

    [Fact]
    public async Task Directory_UsesNumberedFileName()
    {
        File.WriteAllText(P("1.pdf"), "blah");

        Assert.True(await Save(FolderPath, CreateScannedImages(ImageResources.dog)));

        PdfAsserts.AssertImages(P("2.pdf"), ImageResources.dog);
    }

    [Fact]
    public async Task Email_AddsAttachment()
    {
        var emailProviderFactory = new MockEmailProviderFactory(message =>
        {
            Assert.Single(message.Attachments);
            Assert.Equal(P("attachment_2024.pdf"), message.Attachments[0].FilePath);
            Assert.Equal("attachment_2024.pdf", message.Attachments[0].AttachmentName);
        });

        var op = new SavePdfOperation(_pdfExporter, _overwritePrompt, _nameManager, emailProviderFactory);
        Assert.True(Start(op, P("attachment_$(YYYY).pdf"), CreateScannedImages(ImageResources.dog),
            emailMessage: new EmailMessage()));
        Assert.True(await op.Success);

        emailProviderFactory.CheckAsserts();
        emailProviderFactory.VerifyExactlyOneMessageSent();
    }

    [Fact]
    public async Task Concurrent_NumberPlaceholder_ChoosesDistinctFiles()
    {
        // The first file isn't written until OCR finishes, so the second save can't rely on the file existing
        SetUpFakeOcr(ifNoMatch: "hello", delay: 500);
        var ocrParams = new OcrParams("eng", OcrMode.Fast, 0);

        var op1 = CreateOperation();
        Assert.True(Start(op1, P("test$(n).pdf"), CreateScannedImages(ImageResources.dog_b_p300, ImageResources.dog_b_n300),
            ocrParams: ocrParams));
        var op2 = CreateOperation();
        Assert.True(Start(op2, P("test$(n).pdf"), CreateScannedImages(ImageResources.dog_bw), ocrParams: ocrParams));
        Assert.True(await op1.Success);
        Assert.True(await op2.Success);

        Assert.Equal(P("test1.pdf"), op1.FirstFileSaved);
        Assert.Equal(P("test2.pdf"), op2.FirstFileSaved);
        PdfAsserts.AssertImages(P("test1.pdf"), ImageResources.dog_b_p300, ImageResources.dog_b_n300);
        PdfAsserts.AssertImages(P("test2.pdf"), ImageResources.dog_bw);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ocr_DeskewsFirst(bool ocr)
    {
        // The images in the other tests with OCR are already straight, so they aren't changed
        SetUpFakeOcr(new() { { LoadImage(ImageResources.deskewed), "hello" } }, delay: 0);
        var path = P("test.pdf");

        var op = CreateOperation();
        Assert.True(Start(op, path, CreateScannedImages(ImageResources.skewed),
            ocrParams: ocr ? TestOcrParams : OcrParams.Empty));
        Assert.True(await op.Success);

        // Large images with text have more differences because of the compression
        PdfAsserts.AssertImages(path, 10, ocr ? ImageResources.deskewed : ImageResources.skewed);
        if (ocr) PdfAsserts.AssertContainsTextOnce("hello", path);
    }

    [Fact]
    public async Task DocumentName_DeskewsFirst()
    {
        SetUpFakeOcr(new() { { LoadImage(ImageResources.deskewed), PERSON_TEXT } }, delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.skewed));

        PdfAsserts.AssertImages(P($"{PERSON_FILE}.pdf"), 10, ImageResources.deskewed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ocr_DeskewsScannedPdfWithText(bool documentName)
    {
        // A PDF with an image at an angle and hidden text from a previous OCR
        SetUpFakeOcr(ifNoMatch: "previous", delay: 0);
        await _pdfExporter.Export(P("scanned.pdf"), CreateScannedImages(ImageResources.skewed), ocrParams: TestOcrParams);
        SetUpFakeOcr(new() { { LoadImage(ImageResources.deskewed), PERSON_TEXT } }, delay: 0, splitWords: true);
        var images = await new PdfImporter(ScanningContext).Import(P("scanned.pdf")).ToListAsync();
        var path = documentName ? P($"{PERSON_FILE}.pdf") : P("test.pdf");

        if (documentName)
        {
            await SaveDocument(P("$(doc).pdf"), images);
        }
        else
        {
            var op = CreateOperation();
            Assert.True(Start(op, path, images, ocrParams: TestOcrParams));
            Assert.True(await op.Success);
        }

        PdfAsserts.AssertImages(path, 10, ImageResources.deskewed);
        PdfAsserts.AssertContainsTextOnce("Municipalidad", path);
        PdfAsserts.AssertDoesNotContainText("previous", path);
    }

    private const string PERSON_TEXT = "Municipalidad de Tandil\nPaciente: PEREZ, JUAN DNI: 12.345.678";
    private const string PERSON_FILE = "TANDIL-PEREZ-JUAN-12345678-2024-03-07";

    private static readonly OcrParams TestOcrParams = new("spa", OcrMode.Fast, 0);

    private async Task<SavePdfOperation> SaveDocument(string fileName, ICollection<ProcessedImage> images,
        PdfSettings pdfSettings = null, EmailMessage emailMessage = null,
        OverwriteMode overwriteMode = OverwriteMode.Prompt, IEmailProviderFactory emailProviderFactory = null)
    {
        var recognizer = new DocumentRecognizer(ScanningContext, () => DocumentKeywords.Load(P("keywords")));
        Directory.CreateDirectory(P("keywords"));
        var op = new SavePdfOperation(_pdfExporter, _overwritePrompt, _nameManager, emailProviderFactory, recognizer);
        var errors = new List<string>();
        op.Error += (_, args) => errors.Add($"{args.ErrorMessage}: {args.Exception}");
        Assert.True(Start(op, fileName, images, pdfSettings, TestOcrParams, emailMessage, overwriteMode));
        Assert.True(await op.Success, string.Join("\n", errors));
        return op;
    }

    private ProcessedImage CreateQrImage(params string[] qrCodes)
    {
        var image = ImageContext.Create(600, 600 * qrCodes.Length, ImagePixelFormat.RGB24);
        new FillColorImageOp(255, 255, 255, 255).Perform(image);
        foreach (var (qrCode, i) in qrCodes.Select((x, i) => (x, i)))
        {
            var matrix = new MultiFormatWriter().encode(qrCode, BarcodeFormat.QR_CODE, 400, 400);
            var pixels = new byte[400 * 400 * 3];
            for (int p = 0; p < pixels.Length; p++)
            {
                pixels[p] = (byte) (matrix[p / 3 % 400, p / 3 / 400] ? 0 : 255);
            }
            new CopyBitwiseImageOp { DestXOffset = 100, DestYOffset = 100 + 600 * i }
                .Perform(pixels, new PixelInfo(400, 400, SubPixelType.Rgb), image);
        }
        return ScanningContext.CreateProcessedImage(image);
    }

    [Fact]
    public async Task DocumentName()
    {
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);

        var op = await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.dog_b_p300));

        Assert.Equal(P($"{PERSON_FILE}.pdf"), op.FirstFileSaved);
        PdfAsserts.AssertImages(P($"{PERSON_FILE}.pdf"), ImageResources.dog_b_p300);
        // Without a QR code there's no text file
        Assert.Single(Folder.GetFiles());
        // The OCR should be reused for the PDF
        await ScanningContext.OcrEngine!.ReceivedWithAnyArgs(1).ProcessImage(default!, default!, default!, default);
    }

    [Fact]
    public async Task DocumentName_NeverOverwrites()
    {
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.dog_b_p300, ImageResources.dog_b_n300),
            new PdfSettings { SinglePagePdfs = true }, overwriteMode: OverwriteMode.Force);
        await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.dog_bw),
            overwriteMode: OverwriteMode.Confirmed);

        PdfAsserts.AssertImages(P($"{PERSON_FILE}.pdf"), ImageResources.dog_b_p300);
        PdfAsserts.AssertImages(P($"{PERSON_FILE}.1.pdf"), ImageResources.dog_b_n300);
        PdfAsserts.AssertImages(P($"{PERSON_FILE}.2.pdf"), ImageResources.dog_bw);
    }

    [Fact]
    public async Task DocumentName_QrCodes()
    {
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);
        File.WriteAllText(P($"TANDIL-PEREZ-JUAN-12345678-2024-03-01.txt"), "blah");
        var invoice = Convert.ToBase64String("""{"ver":1,"fecha":"2024-03-01","cuit":30123456781,"importe":1500.5}"""u8);

        await SaveDocument(P("$(doc).pdf"),
            [CreateQrImage("hola ñandú", "https://www.afip.gob.ar/fe/qr/?p=" + invoice)]);

        Assert.Equal("blah", File.ReadAllText(P($"TANDIL-PEREZ-JUAN-12345678-2024-03-01.txt")));
        Assert.True(File.Exists(P($"TANDIL-PEREZ-JUAN-12345678-2024-03-01.1.pdf")));
        var text = File.ReadAllText(P($"TANDIL-PEREZ-JUAN-12345678-2024-03-01.1.txt"));
        Assert.Contains("hola ñandú", text);
        Assert.Contains("cuit: 30123456781", text);
        Assert.Contains("importe: 1500.5", text);
        Assert.Contains("DNI: 12345678", text);
    }

    [Fact]
    public async Task DocumentName_ErrorReadingStamps()
    {
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);
        int stampReadings = 0;
        ScanningContext.OcrEngine!.ProcessImage(ScanningContext, Arg.Any<string>(), Arg.Is<OcrParams>(x => x.SparseText),
            Arg.Any<CancellationToken>()).Returns<Task<OcrResult>>(_ =>
        {
            Interlocked.Increment(ref stampReadings);
            throw new IOException("The file is in use");
        });
        var invoice = Convert.ToBase64String("""{"ver":1,"fecha":"2024-03-01","cuit":30123456781,"importe":1500.5}"""u8);

        await SaveDocument(P("$(doc).pdf"), [CreateQrImage("https://www.afip.gob.ar/fe/qr/?p=" + invoice)]);

        Assert.True(stampReadings > 0);
        Assert.True(File.Exists(P("TANDIL-PEREZ-JUAN-12345678-2024-03-01.pdf")));
    }

    [Fact]
    public async Task DocumentName_Email()
    {
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);
        var emailProviderFactory = new MockEmailProviderFactory(message =>
            Assert.Equal($"{PERSON_FILE}.pdf", Assert.Single(message.Attachments).AttachmentName));

        await SaveDocument(P("$(doc).pdf"), [CreateQrImage("hola")], emailMessage: new EmailMessage(),
            emailProviderFactory: emailProviderFactory);

        emailProviderFactory.CheckAsserts();
        Assert.False(File.Exists(P($"{PERSON_FILE}.txt")));
    }

    [Fact]
    public async Task DocumentPlaceholders_FoldersAndInvoices()
    {
        SetUpFakeOcr(ifNoMatch: "Municipalidad de Tandil\nObra Social: OSDE\nRECIBIDO\n12/11/2023", delay: 0,
            splitWords: true);

        await SaveDocument(P("$(municipio)/$(obrasocial)/$(factura) $(emision) $(presentacion).pdf"), [
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2023-11-03")),
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(2, 80, 30123456781, "2023-12-05")),
            // A copy, and a credit note with the same number
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2023-11-03")),
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2023-11-03", type: 8))
        ]);

        var folder = P("TANDIL/OSDE");
        PdfAsserts.AssertPageCount(2, Path.Combine(folder, "00003-00000001 2023-11-03 2023-11-12.pdf"));
        PdfAsserts.AssertPageCount(1, Path.Combine(folder, "00003-00000001 2023-11-03 2023-11-12.1.pdf"));
        // The reception date is before the invoice, so it isn't used
        PdfAsserts.AssertPageCount(1, Path.Combine(folder, "00003-00000002 2023-12-05.pdf"));
        Assert.Contains("Número de factura: 00003-00000002",
            File.ReadAllText(Path.Combine(folder, "00003-00000002 2023-12-05.txt")));
        Assert.Equal(6, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task DocumentPlaceholders_CombinesInvoicesWithoutNumber()
    {
        SetUpFakeOcr(ifNoMatch: "Municipalidad de Tandil\nObra Social: OSDE", delay: 0, splitWords: true);

        await SaveDocument(P("$(obrasocial)/$(municipio) $(emision).pdf"), [
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2023-11-03")),
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(2, 80, 30123456781, "2023-12-05"))
        ]);

        PdfAsserts.AssertPageCount(2, P("OSDE/TANDIL 2023-12-05.pdf"));
    }

    [Fact]
    public async Task DocumentPlaceholders_NothingRecognized()
    {
        SetUpFakeOcr(ifNoMatch: "nada", delay: 0, splitWords: true);

        await SaveDocument(P("$(municipio)/$(obrasocial)/$(presentacion)/$(factura) $(emision).pdf"),
            CreateScannedImages(ImageResources.dog_b_p300));

        Assert.True(File.Exists(P("SIN PUEBLO/SIN OBRA SOCIAL/SIN PRESENTACION/SIN NUMERO SIN EMISION.pdf")));
    }

    [Fact]
    public async Task DocumentName_SplitsAndCombinesDocuments()
    {
        const string town = "Municipalidad de Tandil\n";
        SetUpFakeOcr(new()
        {
            { LoadImage(ImageResources.dog_b_p300), town + "Obra Social: OSDE" },
            { LoadImage(ImageResources.dog_b_n300), "continuación sin datos" },
            { LoadImage(ImageResources.dog_bw), PERSON_TEXT },
            { LoadImage(ImageResources.cat), town + "Obra Social: OSDE otra" }
        }, delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"),
            CreateScannedImages(ImageResources.dog_b_p300, ImageResources.dog_b_n300, ImageResources.dog_bw, ImageResources.cat));

        Assert.Equal(2, Folder.GetFiles().Length);
        PdfAsserts.AssertPageCount(3, P("TANDIL-OSDE-2024-03-07.pdf"));
        PdfAsserts.AssertPageCount(1, P($"{PERSON_FILE}.pdf"));
    }

    [Fact]
    public async Task DocumentName_CombinesInvoicesByCuit()
    {
        SetUpFakeOcr(ifNoMatch: "Municipalidad de Tandil\nObra Social: OSDE", delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"), [
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2026-11-03")),
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(2, 80, 30123456781, "2026-10-05"))
        ]);

        PdfAsserts.AssertPageCount(2, P("TANDIL-OSDE-2026-11-03.pdf"));
        var text = File.ReadAllText(P("TANDIL-OSDE-2026-11-03.txt"));
        Assert.Contains("nroCmp: 1", text);
        Assert.Contains("nroCmp: 2", text);
    }

    [Theory]
    [InlineData(30123456781, 30123456781, true)]
    [InlineData(30123456781, 30712345671, false)]
    public async Task DocumentName_InsurersWithSameInitials(long cuit1, long cuit2, bool combined)
    {
        SetUpFakeOcr(ifNoMatch: "Municipalidad de Tandil\nOBRA SOCIAL DEL PERSONAL DE EJEMPLOS", delay: 0,
            splitWords: true);

        await SaveDocument(P("$(doc).pdf"), [
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(1, 80, cuit1, "2024-03-01")),
            CreateQrImage(DocumentDataExtractorTests.CreateInvoiceQr(2, 80, cuit2, "2024-03-01"))
        ]);

        PdfAsserts.AssertPageCount(combined ? 2 : 1, P("TANDIL-OSPE-2024-03-01.pdf"));
        Assert.Equal(!combined, File.Exists(P("TANDIL-OSPE-2024-03-01.1.pdf")));
    }

    [Fact]
    public async Task DocumentName_InsurersWithSameInitials_WithoutCuit()
    {
        SetUpFakeOcr(new()
        {
            { LoadImage(ImageResources.dog_b_p300), "Municipalidad de Tandil\nOBRA SOCIAL DEL PERSONAL DE EJEMPLOS" },
            { LoadImage(ImageResources.dog_bw), "Municipalidad de Tandil\nOBRA SOCIAL DE PINTORES Y ELECTRICISTAS" }
        }, delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.dog_b_p300, ImageResources.dog_bw));

        PdfAsserts.AssertPageCount(1, P("TANDIL-OSPE-2024-03-07.pdf"));
        PdfAsserts.AssertPageCount(1, P("TANDIL-OSPE-2024-03-07.1.pdf"));
    }

    [Fact]
    public async Task DocumentName_UnrecognizedFilesAreNotCombined()
    {
        SetUpFakeOcr(ifNoMatch: "nada", delay: 0, splitWords: true);
        ProcessedImage FromFile(byte[] image, string path)
        {
            var scanned = CreateScannedImages(image).Single();
            return scanned.WithPostProcessingData(
                scanned.PostProcessingData with { OriginalFilePath = path }, true);
        }

        await SaveDocument(P("$(doc).pdf"),
            [FromFile(ImageResources.dog_b_p300, "a.pdf"), FromFile(ImageResources.dog_b_n300, "b.pdf")]);

        PdfAsserts.AssertImages(P("SIN PUEBLO-2024-03-07.pdf"), ImageResources.dog_b_p300);
        PdfAsserts.AssertImages(P("SIN PUEBLO-2024-03-07.1.pdf"), ImageResources.dog_b_n300);
    }

    private const string UPSIDE_DOWN_TEXT = "SNN :elouejsig OZNvs :ozew uen :opiyedy eg [90S eiqo ap [epos uozew yoyo";

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task DocumentName_RotatedInvoice(int rotation)
    {
        // The QR code has the actual orientation, so the text doesn't need to be read in the original one
        SetUpFakeOcr(ifNoMatch: PERSON_TEXT, delay: 0, splitWords: true);
        var qrCode = DocumentDataExtractorTests.CreateInvoiceQr(1, 80, 30123456781, "2024-03-01");
        using var upright = CreateQrImage(qrCode, qrCode).Render();
        var rotated = ScanningContext.CreateProcessedImage(
            upright.Clone().PerformTransform(new RotationTransform(rotation)));

        await SaveDocument(P("$(doc).pdf"), [rotated]);

        var saved = await new PdfImporter(ScanningContext).Import(P("TANDIL-PEREZ-JUAN-12345678-2024-03-01.pdf"))
            .ToListAsync();
        using var savedImage = Assert.Single(saved).Render();
        Assert.True(savedImage.Height > savedImage.Width);
        Assert.Equal(0, NAPS2.Scan.BarcodeDetector.DetectQrCodes(savedImage)[0].Rotation);
        // The page is only read once, not including the areas that could be stamps
        await ScanningContext.OcrEngine!.Received(1).ProcessImage(Arg.Any<NAPS2.Scan.ScanningContext>(), Arg.Any<string>(),
            Arg.Is<OcrParams>(x => !x.SparseText), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DocumentName_UpsideDownText()
    {
        SetUpFakeOcr(new()
        {
            { LoadImage(ImageResources.dog_b_p300), PERSON_TEXT + "\nFecha: 01/03/2024 Domicilio: Calle 1" },
            { LoadImage(ImageResources.dog_b_p300).PerformTransform(new RotationTransform(180)), UPSIDE_DOWN_TEXT }
        }, delay: 0, splitWords: true);
        var upsideDown = ScanningContext.CreateProcessedImage(
            LoadImage(ImageResources.dog_b_p300).PerformTransform(new RotationTransform(180)));

        await SaveDocument(P("$(doc).pdf"), [upsideDown]);

        PdfAsserts.AssertImages(P($"{PERSON_FILE}.pdf"), ImageResources.dog_b_p300);
    }

    [Fact]
    public async Task DocumentName_UnreadableTextIsNotRotated()
    {
        SetUpFakeOcr(ifNoMatch: UPSIDE_DOWN_TEXT, delay: 0, splitWords: true);

        await SaveDocument(P("$(doc).pdf"), CreateScannedImages(ImageResources.dog_b_p300));

        PdfAsserts.AssertImages(P("SIN PUEBLO-2024-03-07.pdf"), ImageResources.dog_b_p300);
    }
}
