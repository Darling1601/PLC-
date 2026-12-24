ROBOT XYZ - HMI (WPF)  |  Doc nhanh
==================================

DAY LA GI
  Giao dien giam sat va dieu khien robot Cartesian 3 truc X/Y/Z (PLC S7-1200, chuong trinh "ROBOT PLC_V20"),
  giao tiep qua goi tin TCP (TSEND_C / TRCV_C). Viet bang C# / WPF (.NET 8).

CHAY NGAY (che do mo phong, khong can PLC)
  1) Cai .NET 8 SDK:  https://dotnet.microsoft.com/download/dotnet/8.0   (muc SDK, Windows x64)
  2) Bam doi vao  1_CHAY_THU.bat
  (hoac mo RobotHMI.sln bang Visual Studio 2022 va nhan F5)

NOI PLC THAT
  - Bam nut CAI DAT tren man hinh: bo chon "Chay mo phong", nhap IP + cong + vai tro, bam LUU.
  - Tim IP / cong / vai tro / LEN trong TIA Portal: xem HUONG_DAN.docx muc 5.
  - Thanh duoi cung cua man hinh hien "goi tho" PLC gui (hex) de doi chieu.

TAO FILE EXE
  2_TAO_FILE_EXE.bat                    -> thu muc "publish"  (may chay can .NET 8 Desktop Runtime)
  2b_TAO_EXE_KHONG_CAN_CAI_NET.bat      -> thu muc "publish_standalone" (copy di dau chay duoc)

SUA GIAO DIEN / CODE
  - Truc, thong so, canh bao, mau, ket noi:  file hmi.config.json (mo bang Notepad; co chu thich //)
  - Bo cuc man hinh:  RobotHMI\Views\MainWindow.xaml
  - Goi tin PLC:      RobotHMI\Core\PacketPlcClient.cs  (bo cuc offset o dau file)
  - Logic man hinh:   RobotHMI\ViewModels\MainViewModel.cs
  Chi tiet + vi du: HUONG_DAN.docx muc 7 va 8.

LUU Y AN TOAN
  Goi tin cua PLC khong co bit dung khan cap -> dung nut E-STOP cung. Nen them watchdog trong PLC (HUONG_DAN.docx muc 10).
