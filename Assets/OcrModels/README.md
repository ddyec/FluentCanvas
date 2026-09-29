# OCR model files (not checked into Git)

The app uses RapidOcrNet 4.2.0 with the compact PP-OCRv5 Chinese mobile recognizer. Download these four files from the official RapidAI model configuration and place them at the paths shown. The original published program was inspected locally; SHA-256 values below were computed from its model files and match RapidAI's published hashes for the ONNX models.

| App path | Official file / URL | SHA-256 |
| --- | --- | --- |
| `models/v5/ch_PP-OCRv5_mobile_det.onnx` | [RapidAI ModelScope detector](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv5/det/ch_PP-OCRv5_det_mobile.onnx) — save under the app's expected name `ch_PP-OCRv5_mobile_det.onnx` | `4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae` |
| `models/v5/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx` | [RapidAI ModelScope orientation classifier](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv5/cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx) | `54379ae5174d026780215fc748a7f31910dee36818e63d49e17dc598ecc82df7` |
| `Assets/OcrModels/ch_PP-OCRv5_rec_mobile.onnx` | [RapidAI ModelScope Chinese recognizer](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.9.2/onnx/PP-OCRv5/rec/ch_PP-OCRv5_rec_mobile.onnx) | `5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5` |
| `Assets/OcrModels/ppocrv5_dict.txt` | [RapidAI C# OCR project dictionary](https://raw.githubusercontent.com/RapidAI/RapidOCRCSharp/main/RapidOCRConsole/models/ppocrv5_dict.txt) | `d1979e9f794c464c0d2e0b70a7fe14dd978e9dc644c0e71f14158cdf8342af1b` |

The detector is about 4.6 MiB, the orientation classifier about 1.0 MiB, and the recognizer about 15.9 MiB. The dictionary is about 73 KiB. Keep these files out of Git; repository ignore rules cover ONNX weights and model dictionaries.

After downloading, verify the SHA-256 values before use. In PowerShell:

```powershell
Get-FileHash .\models\v5\ch_PP-OCRv5_mobile_det.onnx -Algorithm SHA256
Get-FileHash .\models\v5\ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx -Algorithm SHA256
Get-FileHash .\Assets\OcrModels\ch_PP-OCRv5_rec_mobile.onnx -Algorithm SHA256
Get-FileHash .\Assets\OcrModels\ppocrv5_dict.txt -Algorithm SHA256
```

The code expects those exact paths relative to the application directory. The ONNX model weights are from the PaddleOCR/RapidOCR PP-OCRv5 release (Apache-2.0 attribution is recorded in `THIRD-PARTY-NOTICES.txt`).
