using System.Globalization;
namespace MusicCenter.Core;

/// <summary>
/// The 50 character and mood scores (25..74). Each formula names its inputs and the table addresses of its coefficients;
/// the coefficients themselves come from <see cref="ToneTables"/>. The order of terms matters: sums round differently otherwise.
/// </summary>
static class ToneScores
{
    // Dhhhh / Fhhhh = float64 / float32 at 0x3hhhh. sq(x,c,r) = (x-c)^2 + r in float32. bell(s,w) = exp(-s^2 w). b4(s,w) = exp(s^2 w). pct = 0..1 to percent.
    internal const string Formulas = """
        25: z55*Ddc60-(trans5*Ddc58+deg0*Ddc50)-z37*Ddc48+z9*Ddc40+z31*Ddc38-z57*Ddc30-z0*Ddc28+tempoReg*Ddc20-tempoSpread*Ddc18-z24*Ddc10+Ddc08
        26: exp(neg(pow(float(z7-Fdc00)*float(z7-Fdc00),D9f58))*Ddbf0)*Ddbe8+(deg5*Ddbe0-deg0*Ddbd8-z44*Ddbd0+z4*Ddbc8-trans4*Ddbc0-z23*Ddbb8-decayB*Ddbb0+z47*Ddba8+z42*Ddba0-z9*Ddb98+
        z55*Ddb90+chordClarity*Ddb88+majorRatio*Ddb80-z46*Ddb78+deg3*Ddb70+z38*Ddb68-valleyB*Ddb60+z56*Ddb58+deg4*Ddb50+z35*F9f60+keyClarity*Ddb48-z27*Ddb40+chordVariety*Ddb38-z40*Ddb30)-
        exp(neg(pow(float(z28-Fdbfc)*float(z28-Fdbfc),D9f58))*Ddb28)*Ddb20+exp(neg(pow(float(z13-Fdbf8)*float(z13-Fdbf8),D9f58))*Ddb18)*Ddb10+Ddb08
        27: z11*Ddaf0+z8*Ddae8-deg3*Ddae0-z48*Ddad8+lowMid*Ddad0-peakSharp*Ddac8+z18*Ddac0-z10*Ddab8+z44*Ddab0+corrSame*Ddaa8-z43*Ddaa0+z4*Dda98+z53*Dda90+tempoReg*Dda88+z39*Dda80+
        z9*Dda78-exp(neg(F9f64*float(F9f64*float(deg0-Fdafc)*float(deg0-Fdafc))*float(F9f64*float(deg0-Fdafc)*float(deg0-Fdafc)))*Dda70)*Dda68+exp(neg(F9f64*float(F9f64*float(z41-
        Fdb00)*float(z41-Fdb00))*float(F9f64*float(z41-Fdb00)*float(z41-Fdb00)))*Dda60)*Dda58-exp(neg(F9f64*float(F9f64*float(z20-Fdaf8)*float(z20-Fdaf8))*float(F9f64*float(z20-
        Fdaf8)*float(z20-Fdaf8)))*Dda50)*Dda48+Dda40
        28: highMid*Dda38-z39*Dda30-z1*Dda28+z57*Dda20+majorRatio*Dda18-z48*Dda10+z16*Dda08-z10*Dda00+z40*Dd9f8-decayB*Dd9f0+z60*Dd9e8-z58*Dd9e0-z18*Dd9d8-z8*Dd9d0-chordVariety*Dd9c8+
        z50*Dd9c0+deg1*Dd9b8+z33*Dd9b0+tempoSpread*Dd9a8-z25*Dd9a0-z11*Dd998-tempoReg*Dd990-z9*Dd988+trans5*Dd980+z62*Dd978-z53*Dd970+z42*Dd968+Dd960
        29: z32*Dd958+z59*Dd950+z61*Dd948+trans1*Dd940+z8*Dd938+z26*Dd930+z11*Dd928+z62*Dd920+z10*Dd918+z43*Dd910+levelVar*Dd908-trans6*Dd900-z45*Dd8f8-z31*Dd8f0-z23*Dd8e8-z12*Dd8e0-
        deg5*Dd8d8-z18*Dd8d0+z0*Dd8c8-chordVariety*Dd8c0-majorRatio*Dd8b8-z58*Dd8b0-z1*Dd8a8+z56*Dd8a0+peakHeight*Dd898-deg1*Dd890-z15*Dd888+peakSharp*Dd880-deg0*Dd878+z63*Dd870-
        valleyB*Dd868-z33*Dd860+z2*Dd858-deg4*Dd850-z52*Dd848-decayB*Dd840-z16*Dd838-z48*Dd830+Dd828
        30: z32*Dd820-keyClarity*Dd818-z17*Dd810-z14*Dd808-z7*Dd800-z59*Dd7f8+deg5*Dd7f0-z13*Dd7e8-peakHeight*Dd7e0+z60*Dd7d8+trans4*Dd7d0-z41*Dd7c8+z27*Dd7c0-z25*Dd7b8-z18*Dd7b0-z9*Dd7a8-
        z2*Dd7a0+z56*Dd798-z54*Dd790+z29*Dd788+z15*Dd780+z46*Dd778-z1*Dd770-peakSharp*Dd768-trans7*Dd760+fluxBalance*Dd758+trans3*Dd750+z5*Dd748+z50*Dd740+deg0*Dd738-z20*Dd730+
        valleyB*Dd728-z10*Dd720+tempoSpread*Dd718+tempoReg*Dd710+lowMid*Dd708+chordVariety*Dd700+Dd6f8
        31: t0=z58-Fd6f4;bell(sq(decayB,Fd590),Dd610)*Dd588+(bell(sq(z6,Fd5a8),Dd5a0)*Dd598+(bell(sq(z33,Fd5e8),Dd5e0)*Dd5d8+(bell(sq(levelVar,Fd6f0),Dd6e8)*Dd6e0+(z45*Dd6d8+
        chordVariety*Dd6d0-z44*Dd6c8+z26*Dd6c0+z4*Dd6b8-peakCount*Dd6b0-z49*Dd6a8-z9*Dd6a0+peakSharp*Dd698+z6*Dd690+constB*F9f60+corrSame*Dd688-z8*Dd680+z48*Dd678-fluxBalance*Dd670+
        z0*Dd668-z32*Dd660-z30*Dd658-z10*Dd650+z42*Dd648+deg0*Dd640-z1*Dd638)-exp(neg(float(constB*constB+sq(corrShift,Fd630))*float(constB*constB+sq(corrShift,Fd630)))*Dd628)*Dd620-
        bell(sq(z52,Fd618),Dd610)*Dd608-bell(sq(z10,Fd600),Dd5f8)*Dd5f0)-bell(sq(z46,Fd5d0),Dd5c8)*Dd5c0-exp(neg(float(F9f64*t0*t0)*float(F9f64*t0*t0))*Dd5b8)*Dd5b0))-
        bell(sq(tempoReg,Fd580),Dd578)*Dd570+Dd568
        32: z9*Dd560-(z46*Dd558+z28*Dd550)+corrSame*Dd548-trans9*Dd540-z42*Dd538-chordVariety*Dd530-decayB*Dd528-z32*Dd520-majorRatio*Dd518+z12*Dd510+z1*Dd508+z58*Dd500+z22*Dd4f8-
        deg4*Dd4f0+deg0*Dd4e8+z57*Dd4e0-z21*Dd4d8-z60*Dd4d0-z45*Dd4c8+z23*Dd4c0-z11*Dd4b8+Dd4b0
        33: z17*Dd4a8-trans7*Dd4a0+deg2*Dd498+z25*Dd490-z55*Dd488+deg5*Dd480-z1*Dd478-trans8*Dd470-z62*Dd468+z60*Dd460-keyClarity*Dd458+trans0*Dd450-tempoReg*Dd448+Dd440
        34: z58*Dd438-(z22*Dd430+z61*Dd428+decayB*Dd420)+trans6*Dd418+lowMid*Dd410+z44*Dd408+z57*Dd400+z54*Dd3f8-z48*Dd3f0+z15*Dd3e8-z12*Dd3e0-z30*Dd3d8+trans3*Dd3d0-trans0*Dd3c8+
        levelVar*Dd3c0+Dd3b8
        35: bell(sq(trans6,Fd600),Dd348)*Dd340+(bell(sq(trans8,Fd360,sq(trans5,Fd364)),Dd358)*Dd350+(z62*Dd3b0+z37*Dd3a8+z23*Dd3a0-z21*Dd398+deg1*Dd390-majorRatio*Dd388+z6*Dd380+
        deg4*Dd378-bell(sq(z38,Fdc00),Dd370)*Dd368))-bell(sq(z22,Fd338),Dda50)*Dd330+Dd328
        36: pct(z16*Db0b8+z0*Db0b0-z12*Db0a8+peakHeight*Db0a0-z23*Db098+z30*Db090+z10*Db088-tempoReg*Db080+trans8*Db078+z6*Db748-z40*Db8a0-z31*Db070+z28*Db068-deg1*Db060-z24*Db058+
        trans1*Db050-z25*Db4f0-z15*Db048+z29*Db040+chordClarity*Db038-z52*Db030+z5*Db028+corrShift*Db520+z9*Db020+z20*Db018+peakSharp*Db010+z17*Db008-deg3*Db000+corrSame*Daff8-deg5*Db180-
        z55*Daff0+z50*Dafe8+z56*Dafe0+tempoSpread*Dafd8-z18*Dafd0-z21*Dafc8+z38*Dafc0-z2*Dafb8-z8*Dafb0+z27*Db8d0-z26*Dafa8-levelVar*Dafa0-z59*Daf98-fluxBalance*Daf90+z3*D9f68+z33*Daf88-
        trans9*Daf80+keyClarity*Daf78-z11*Daf70-trans3*Daf68-trans6*Daf60+peakCount*Daf58+z61*Daf50+z57*Db580+z63*Daf48+z44*Daf40+z47*Daf38+lowMid*Daf30+z32*Daf28+z13*Daf20-z49*Daf18+
        z54*Daf10-z34*Daf08-z60*Daf00-highMid*Daef8-chordVariety*Daef0-z39*Daee8+trans0*Db718-trans7*Daee0+z53*Daed8-z22*Daed0+z43*Daec8-z4*Daec0-deg0*Daeb8-valleyB*Daeb0+z14*Daea8-
        z42*Daea0+trans5*Db560-deg2*Dae98-trans4*Db720+(z19+z35)*D9f68+trans2*Dae90-z46*Dae88-deg4*Dae80-z41*Dae78+z36*Dae70+z7*Dae68-z62*Dae60-z37*Dae58+z58*Dae50+z51*D9f68-
        majorRatio*Dae48-decayB*Dae40-z48*Dae38+constB*D9f68-z45*Dae30+z1*Dae28+Dae20)
        37: pct(z44*Db5f8-z14*Db1a8+z1*Db1a0-z41*Db198-z25*Db190+z61*Db188-z31*Db180-deg4*Db178-z4*Db170-z47*Db168+z46*Db160+z15*Db158-deg3*Db150-trans4*Db8d0+z12*Db148-z45*Db140-
        z29*Db138-majorRatio*Db130-z48*Db128+trans1*Db120-highMid*Db118+z21*Db110-chordClarity*Db108-trans6*Db100+z49*Db0f8-z10*Db0f0+peakCount*Db0e8+chordVariety*Db0e0-deg1*Db0d8-
        z9*Db0d0+z32*Db0c8+Db0c0)
        38: pct(z13*Db918+z6*Db910-z18*Db908+tempoReg*Db900+z56*Db8f8+z21*Db8f0-deg5*Db8e8+z17*Db8e0-tempoSpread*Db8d8-trans3*Db8d0-z47*Db8c8+z32*Db8c0+z27*Db8b8+z36*Db8b0-z8*Db8a8-
        z55*Db8a0-deg2*Db898+peakCount*Db890-z4*Db888-z25*Db880-z63*Db878-trans9*Db870-lowMid*Db868+z31*Db860+z58*Db858+trans0*Db850-keyClarity*Db848+z15*Db840+z61*Db838+z9*Db830-
        corrSame*Db828-z7*Db820+z12*Db818+decayB*Db810+z11*Db808-trans6*Db800-z44*Db7f8-deg1*Db7f0-levelVar*Db7e8-trans7*Db7e0-z50*Db7d8+z53*Db7d0+z33*Db7c8-z38*Db7c0-z14*Db7b8+
        chordVariety*Db7b0+z3*D9f68+z34*Db7a8-z28*Db7a0+corrShift*Db798-z37*Db790-z54*Db788+valleyB*Db780-majorRatio*Db778+z26*Db770-z49*Db768+z2*Db760+z23*Db758-trans2*Db7a8-
        chordClarity*Db750+z46*Db748-z60*Db740+trans1*Db738-z30*Db730+z42*Db728-z48*Db720+trans5*Db718-z45*Db710-z22*Db708-z59*Db700-peakHeight*Db6f8-peakSharp*Db6f0+z20*Db6e8-deg4*Db6e0+
        z62*Db6d8-deg0*Db6d0-deg3*Db6c8-z24*Db6c0+highMid*Db6b8+z5*Db6b0+z57*Db6a8+z19*D9f68-z0*Db6a0+z35*D9f68-fluxBalance*Db698+z43*Db690+z39*Db688+z40*Db680-z41*Db678-z29*Db670-
        trans8*Db698+z51*D9f68-z52*Db668+z16*Db660+trans4*Db658-z10*Db650-z1*Dbc20+constB*D9f68-Db648)
        39: bell(sq(z14,Fd178),Dd170)*Dd168+(bell(sq(z25,Fd190),Dd188)*Dd180+(bell(sq(trans0,Fd360),Dd1a0)*Dd198+(bell(sq(z27,Fd1b8,sq(z18,Fdb00)),Dd1b0)*Dd1a8+
        (bell(sq(lowMid,Fd1e8),Dd1e0)*Dd1d8+(bell(sq(z4,Fd5a8),Dd250)*Dd248+(bell(sq(peakHeight,Fd580),Dd260)*Dd258+(bell(sq(fluxBalance,Fd278),Dd270)*Dd268+(trans5*Dd320+
        tempoSpread*Dd318-z13*Dd310-z40*Dd308-z18*Dd300+z52*Dd2f8+z16*Dd2f0+z8*Dd2e8-z29*Dd2e0+trans1*Dd2d8-z30*Dd2d0+z14*Dd2c8+corrSame*Dd2c0+peakHeight*Dd2b8-peakCount*Dd2b0-z60*Dd2a8-
        bell(sq(z45,Fd630),Dd2a0)*Dd298-bell(sq(corrShift,Fd290),Dd288)*Dd280)))-bell(sq(z22,Fd240),Dd238)*Dd230-bell(sq(levelVar,Fd228),Dd220)*Dd218-
        bell(sq(chordClarity,Fdbfc,sq(highMid,Fd364,sq(z32,Fd210))),Dd208)*Dd200-bell(sq(trans0,Fdb00),Dd1f8)*Dd1f0)-bell(sq(z56,Fd1d0),Dd1c8)*Dd1c0))))+Dd160
        40: pct(z25*Dab58-z61*Dab50-tempoSpread*Dab48-z47*Dab40-z44*Dab38-corrShift*Dab30+z21*Dab28-chordClarity*Dab20-z40*Dab18-trans9*Dab10-deg1*Db670-z58*Dab08-z50*Dab00-tempoReg*Daaf8+
        deg3*Dae50+z9*Daaf0+z17*Daae8+z2*Daae0-z33*Daad8-deg0*Daad0-z27*Daac8-z62*Daac0+z54*Db7a8-trans5*Daab8+z20*Daab0-z5*Daaa8+highMid*Daaa0+deg4*Daa98-z24*Daff0-z28*Daa90+z8*Daa88+
        trans8*Db8c8-trans7*Db740-trans6*Daa80+z23*Daa78-fluxBalance*Daa70+z48*Daa68+z34*Db6e0+z42*Daa60+keyClarity*Daa58-z7*Daa50-lowMid*Daa48+z26*Daa40+z15*Daa38-trans0*Db7e8-z32*Daa30+
        z3*D9f68+z41*Daa28+z16*Daa20+trans4*Daa18-peakHeight*Daf58+z46*Daa10-z43*Daa08-z11*Daa00+z12*Da9f8-trans1*Da9f0+z45*Da9e8+valleyB*Da9e0-z4*Da9d8+decayB*Da9d0+z18*Da9c8-z31*Da9c0-
        chordVariety*Da9b8-majorRatio*Db580+z6*Da9b0+z29*Da9a8-z56*Db008-z10*Da9a0-deg5*Daae8+z30*Da998-z14*Da990-z49*Daa90-peakCount*Da988-deg2*Daa68-z0*Da980+z57*Da978+z59*Dae50-
        z38*Da970+corrSame*Da968-z53*Da960+(z19+z35)*D9f68+z63*Da958+z60*Da950+peakSharp*Da948+z39*Da940-trans2*Daaa0+z1*Da938-z13*Da930+z51*D9f68+trans3*Da928-levelVar*Da920+z36*Da918-
        z22*Da910+constB*D9f68+z37*Dacf8-z52*Da908-z55*Da900-Da8f8)
        41: z57*Dd158-(z11*Dd150+z30*Dd148)-z20*Dd140-z44*Dd138+z26*Dd130-z12*Dd128-z0*Dd120-decayB*Dd118+z50*Dd110-z36*Dd108+z23*Dd100-tempoReg*Dd0f8-trans4*Dd0f0+z52*Dd0e8-z7*Dd0e0+
        z6*Dd0d8+keyClarity*Dd0d0-trans0*Dd0c8+z10*Dd0c0-chordVariety*Dd0b8-z27*Dd0b0+z46*Dd0a8+Dd0a0
        42: deg0*Dd098-trans7*Dd090+z60*Dd088+z7*Dd080-z61*Dd078-z50*Dd070+z56*Dd068-z37*Dd060-z31*Dd058+z30*Dd050+z26*Dd048+peakHeight*Dd040+peakSharp*Dd038+decayB*Dd030+z22*Dd028-
        z16*Dd020+highMid*Dd018-z32*Dd010-z11*Dd008+trans5*Dd000-trans2*Dcff8+z59*Dcff0+z48*Dcfe8-z17*Dcfe0+lowMid*Dcfd8+levelVar*Dcfd0+corrSame*Dcfc8-z39*Dcfc0+keyClarity*Dcfb8+z15*Dcfb0+
        corrShift*Dcfa8-z44*Dcfa0+z4*Dcf98-Dcf90
        43: z14*Dcf88-(z63*Dcf80+decayB*Dcf78+chordVariety*Dcf70)-z0*Dcf68+deg3*Dcf60-z31*Dcf58+z29*Dcf50-z4*Dcf48+z49*Dcf40+z58*Dcf38+z62*Dcf30+levelVar*Dcf28-z54*Dcf20+z24*Dcf18-
        z20*Dcf10+deg0*Dcf08+lowMid*Dcf00-z56*Dcef8-z42*Dcef0-z26*Dcee8-valleyB*Dcee0+z50*Dced8+trans5*Dced0+z17*Dcec8+z3*F9f60+z43*Dcec0+z28*Dceb8+keyClarity*Dceb0+z23*Dcea8-z7*Dcea0-
        z16*Dce98-z15*Dce90+Dce88
        44: z61*Dce80+z53*Dce78+z7*Dce70-z52*Dce68-corrShift*Dce60+decayB*Dce58-z56*Dce50+z63*Dce48+z4*Dce40+z42*Dce38+tempoSpread*Dce30+fluxBalance*Dce28-z14*Dce20-trans1*Dce18-z60*Dce10-
        z41*Dce08+z26*Dce00+trans6*Dcdf8+z18*Dcdf0+trans5*Dcde8+constB*F9f60-z28*Dcde0+trans9*Dcdd8-trans4*Dcdd0-z44*Dcdc8-z21*Dcdc0+z15*Dcdb8-chordClarity*Dcdb0+trans3*Dcda8+Dcda0
        45: tempoSpread*Dcd98-z24*Dcd90-z14*Dcd88-corrSame*Dcd80+z12*Dcd78+z41*Dcd70+z40*Dcd68-z7*Dcd60-lowMid*Dcd58-deg2*Dcd50+z39*Dcd48+z37*Dcd40-z27*Dcd38-z26*Dcd30+z15*Dcd28-z2*Dcd20-
        trans0*Dcd18-z11*Dcd10+deg1*Dcd08-z55*Dcd00-z61*Dccf8-z59*Dccf0-z38*Dcce8+z9*Dcce0-z10*Dccd8+z50*Dccd0+z54*Dccc8-z48*Dccc0+z23*Dccb8-peakSharp*Dccb0+majorRatio*Dcca8+z49*Dcca0-
        peakHeight*Dcc98+z60*Dcc90+z53*Dcc88-z43*Dcc80+decayB*Dcc78-trans2*Dcc70+Dcc68
        46: bell(sq(z46,Fdbfc),Dcb28)*Dcb20+(bell(sq(tempoSpread,Fd228),Dcb38)*Dcb30+(bell(sq(z59,Fd210),Dcb48)*Dcb40+(bell(sq(decayB,Fd618),Dd220)*Dcb50+(bell(sq(z25,Fcb68),Dcb60)*Dcb58+
        (bell(sq(z39,Fdb00),Dcb88)*Dcb80+(bell(sq(lowMid,Fd228),Dcc60)*Dcc58+(z56*Dcc50-(z53*Dcc48+majorRatio*Dcc40)+deg4*Dcc38+z2*Dcc30-z36*Dcc28-z23*Dcc20-tempoReg*Dcc18+z59*Dcc10-
        z15*Dcc08+z10*Dcc00-z1*Dcbf8+highMid*Dcbf0-chordClarity*Dcbe8-z50*Dcbe0)+z29*Dcbd8+z14*Dcbd0+z7*Dcbc8+z0*Dcbc0+tempoSpread*Dcbb8+deg2*Dcbb0-
        bell(sq(z45,Fd5e8,sq(trans2,Fd210)),Dd1f8)*Dcba8-bell(sq(z45,Fcba0),Dcb98)*Dcb90)-bell(sq(z4,Fd210),Dcb78)*Dcb70)))))+Dcb18
        47: decayB*Dcb10-z21*Dcb08+z29*Dcb00-z14*Dcaf8-z2*Dcaf0-z31*Dcae8-z8*Dcae0+z56*Dcad8+chordVariety*Dcad0-z25*Dcac8+trans6*Dcac0+trans2*Dcab8+fluxBalance*Dcab0+z57*Dcaa8+z24*Dcaa0+
        z13*Dca98+peakHeight*Dca90+z37*Dca88+trans5*Dca80+valleyB*Dca78-majorRatio*Dca70+z62*Dca68-z53*Dca60+z15*Dca58+z18*Dca50+z51*F9f60-Dca48
        48: bell(sq(tempoReg,Fd600),Dc8c0)*Dc8b8+(bell(sq(z4,Fd1e8),Dcb28)*Dc948+(bell(sq(tempoSpread,Fd338),Dc958)*Dc950+(bell(sq(z8,Fd228),Dc968)*Dc960+
        (bell(sq(highMid,Fdbf8),Dca30)*Dca28+bell(sq(corrShift,Fca40),Dcb78)*Dca38+(z11*Dca20-z47*Dca18-tempoReg*Dca10+z59*Dca08+z22*Dca00-z20*Dc9f8+decayB*Dc9f0-z1*Dc9e8-z61*Dc9e0+
        z21*Dc9d8+z49*Dc9d0-z8*Dc9c8)+z41*Dc9c0+z56*Dc9b8+z40*Dc9b0+z31*Dc9a8+highMid*Dc9a0-bell(sq(z61,Fc998),Dc990)*Dc988-bell(sq(z32,Fc980),Dc978)*Dc970)))-
        bell(sq(trans4,Fc940),Dc938)*Dc930-bell(sq(z58,Fd5d0),Dc928)*Dc920-bell(sq(levelVar,Fd1e8),Dc918)*Dc910-bell(sq(z9,Fc908),Dc900)*Dc8f8-bell(sq(z32,Fc8f0),Dc8e8)*Dc8e0-
        bell(sq(chordClarity,Fc8d8),Dc8d0)*Dc8c8)+Dc8b0
        49: bell(sq(z6,Fd5a8),Dc7a8)*Dc7a0+(bell(sq(highMid,Fdbfc),Dc7b8)*Dc7b0+(bell(sq(z56,Fd364),Dc7d8)*Dc7d0+(z45*Dc8a8-z18*Dc8a0-z61*Dc898-z2*Dc890+z59*Dc888+trans0*Dc880+z57*Dc878+
        z54*Dc870-z48*Dc868-z24*Dc860+z44*Dc858-z42*Dc850+z17*Dc848+z33*Dc840+z36*Dc838+z8*Dc830+peakCount*Dc828+chordClarity*Dc820-z14*Dc818-z10*Dc810-chordVariety*Dc808-
        bell(sq(trans1,Fd338),Dc800)*Dc7f8-bell(sq(z48,Fc7f0),Dc7e8)*Dc7e0)-bell(sq(z36,Fd5a8),Dc7c8)*Dc7c0))+Dc798
        50: z11*Dc790-decayB*Dc788+trans3*Dc780-z31*Dc778+z9*Dc770-trans0*Dc768-deg3*Dc760-z58*Dc758-z5*Dc750+highMid*Dc748-trans9*Dc740+trans7*Dc738+z34*Dc730-z4*Dc728+chordClarity*Dc720-
        trans5*Dc718+trans2*Dc710+z44*Dc708+z37*Dc700-z21*Dc6f8-z12*Dc6f0-z33*Dc6e8-valleyB*Dc6e0-trans4*Dc6d8+z62*Dc6d0-z14*Dc6c8+z55*Dc6c0+tempoSpread*Dc6b8+z2*Dc6b0-lowMid*Dc6a8+Dc6a0
        51: bell(sq(trans5,Fd190),Dcb88)*Dc698+(z13*Dc690-z37*Dc688+fluxBalance*Dc680-z26*Dc678+valleyB*Dc670-z54*Dc668-z33*Dc660+z32*Dc658+z12*Dc650-z4*Dc648-z63*Dc640-z57*Dc638+
        z34*Dc630+z43*Dc628-highMid*Dc620+z61*Dc618-z0*Dc610+z23*Dc608+constB*F9f60-deg0*Dc600)-bell(sq(z4,Fd5a8),Dc5f8)*Dc5f0+Dc5e8
        52: z41*Dc5e0-z48*Dc5d8+z5*Dc5d0+z34*Dc5c8+z43*Dc5c0+z27*Dc5b8+z9*Dc5b0+z21*Dc5a8-lowMid*Dc5a0-corrShift*Dc598+z54*Dc590+trans1*Dc588+z56*Dc580+z57*Dc578-z47*Dc570-z1*Dc568+
        z62*Dc560+highMid*Dc558+z55*Dc550-z53*Dc548+z12*Dc540-z6*Dc538+z2*Dc530+z4*Dc528-decayB*Dc520+tempoSpread*Dc518-peakCount*Dc510-peakSharp*Dc508-z39*Dc500-z18*Dc4f8-trans8*Dc4f0-
        z63*Dc4e8+z15*Dc4e0+z0*Dc4d8+corrSame*Dc4d0+Dc4c8
        53: bell(sq(z28,Fdb00),Dc380)*Dc378+(bell(sq(z40,Fc398,sq(trans9,Fc39c)),Dc390)*Dc388+(bell(sq(z61,Fdc00,sq(z46,Fc8f0)),Dc3a8)*Dc3a0+(bell(sq(z4,Fd5a8),Dc3e8)*Dc3e0+
        (bell(sq(trans2,Fc4b0,sq(z2,Fd240)),Dc4a8)*Dc4a0+exp(float(p2(sq(deg4,Fd1d0))*Fc4c0))*Dc4b8+(z28*Dc498-(z60*Dc490+chordClarity*Dc488)+z52*Dc480-z49*Dc478+z13*Dc470-decayB*Dc468-
        z34*Dc460-z9*Dc458+deg3*Dc450+lowMid*Dc448-z32*Dc440+z33*Dc438+deg4*Dc430+z22*Dc428-z15*Dc420)+z25*Dc418-bell(sq(fluxBalance,Fc410),Dc408)*Dc400-
        bell(sq(tempoReg,Fd190),Dc3f8)*Dc3f0)-bell(sq(peakHeight,Fd210),Dc3d8)*Dc3d0-bell(sq(deg0,Fc8f0),Dc3c8)*Dc3c0-bell(sq(z47,Fc3b8),Dd370)*Dc3b0)))-
        bell(sq(z26,Fd1b8,sq(z9,Fd6f0)),Dc370)*Dc368+Dc360
        54: bell(sq(tempoSpread,Fd360),Dda70)*Dc218+(bell(sq(z38,Fdb00),Dc238)*Dc230+(bell(sq(z20,Fc268),Dc7d8)*Dc260+(bell(sq(fluxBalance,Fd360,sq(z54,Fc358)),Dd5e0)*Dc350+(z49*Dc348+
        z47*Dc340-z1*Dc338+chordVariety*Dc330-trans9*Dc328-decayB*Dc320+majorRatio*Dc318-deg0*Dc310+z16*Dc308-trans0*Dc300-z33*Dc2f8-z20*Dc2f0-z11*Dc2e8+z50*Dc2e0-z31*Dc2d8+z24*Dc2d0-
        z18*Dc2c8+z32*Dc2c0+z61*Dc2b8-z26*Dc2b0-z44*Dc2a8+deg1*Dc2a0-z37*Dc298)-bell(sq(z42,Fc290),Dc288)*Dc280-bell(sq(z12,Fd210),Dc278)*Dc270)-
        bell(sq(fluxBalance,Fc7f0,sq(z11,Fd190)),Dc258)*Dc250-bell(sq(z53,Fc940),Dc248)*Dc240)-bell(sq(z4,Fd5a8),Dc228)*Dc220)+Dc210
        55: z29*Dc208-trans0*Dc200+z18*Dc1f8+z2*Dc1f0+z4*Dc1e8-tempoSpread*Dc1e0+z5*Dc1d8+trans6*Dc1d0-bell(sq(z48,Fdc00),Dc1c8)*Dc1c0-bell(sq(z39,Fc1b8),Dc1b0)*Dc1a8-
        bell(sq(z17,Fc4b0),Dc1a0)*Dc198-bell(sq(z2,Fc940),Dc918)*Dc190-bell(sq(z60,Fc410),Dc188)*Dc180+Dc178
        56: bell(sq(z53,Fd178),Dbff0)*Dbfe8+(bell(sq(z45,Fc008,sq(z38,Fd5a8)),Dc000)*Dbff8+(bell(sq(trans5,Fc4b0,sq(deg5,Fd5d0)),Dc018)*Dc010+(bell(sq(tempoReg,Fc8f0),Dc050)*Dc048+
        (bell(sq(z8,Fc078,sq(deg1,Fc07c)),Dc070)*Dc068+(bell(sq(trans8,Fd6f4,sq(z4,Fdaf8,sq(z21,Fc940))),Dc7c8)*Dc0a8+(bell(sq(z11,Fc170),Dc168)*Dc160+(z2*Dc158-z25*Dc150-z40*Dc148-
        highMid*Dc140+z14*Dc138+trans7*Dc130+peakCount*Dc128+z31*Dc120-z21*Dc118+z1*Dc110-peakSharp*Dc108-z50*Dc100+z48*Dc0f8-z9*Dc0f0-chordClarity*Dc0e8+z6*Dc0e0+z43*Dc0d8+z19*F9f60+
        z0*Dc0d0-z41*Dc0c8)-bell(sq(z16,Fd240),Dc380)*Dc0c0-bell(sq(z43,Fd1e8),Dc0b8)*Dc0b0)-bell(sq(z52,Fd190),Dc0a0)*Dc098-bell(sq(deg0,Fc090),Dc088)*Dc080)-
        bell(sq(z63,Fc060),Dc188)*Dc058)-bell(sq(trans0,Fd5d0),Dc040)*Dc038-bell(sq(z16,Fc030),Dc028)*Dc020)))-bell(sq(z50,Fd6f4),Dbfe0)*Dbfd8-bell(sq(z5,Fbfd0,sq(z50,Fbfd4)),Dbfc8)*Dbfc0+
        Dbfb8
        57: deg4*Dbfb0-z41*Dbfa8-chordVariety*Dbfa0+z48*Dbf98-majorRatio*Dbf90-z61*Dbf88+z29*Dbf80+z15*Dbf78+trans4*Dbf70+z13*Dbf68+valleyB*Dbf60-trans6*Dbf58+z49*Dbf50-fluxBalance*Dbf48+
        z56*Dbf40+corrSame*Dbf38-z55*Dbf30-z40*Dbf28+peakHeight*Dbf20-corrShift*Dbf18+chordClarity*Dbf10-trans7*Dbf08+z25*Dbf00-z9*Dbef8-trans8*Dbef0-z62*Dbee8+Dbee0
        58: chordVariety*Dbed8+z24*Dbed0-z22*Dbec8+z32*Dbec0+z23*Dbeb8-z33*Dbeb0+corrShift*Dbea8-deg0*Dbea0-z28*Dbe98-z26*Dbe90-z8*Dbe88-z12*Dbe80-majorRatio*Dbe78+z57*Dbe70+Dbe68
        59: trans7*Dbe60-(z45*Dbe58+tempoSpread*Dbe50+fluxBalance*Dbe48)+z13*Dbe40-valleyB*Dbe38-deg5*Dbe30+z59*Dbe28+z48*Dbe20-z44*Dbe18+z25*Dbe10-z4*Dbe08-lowMid*Dbe00+corrShift*Dbdf8+
        peakSharp*Dbdf0-trans1*Dbde8+deg1*Dbde0+z7*Dbdd8-z6*Dbdd0-levelVar*Dbdc8-z55*Dbdc0-z32*Dbdb8-z16*Dbdb0+peakHeight*Dbda8-trans9*Dbda0+trans2*Dbd98+peakCount*Dbd90-z60*Dbd88+
        z34*Dbd80-z29*Dbd78+z11*Dbd70-z5*Dbd68+chordClarity*Dbd60+z9*Dbd58+decayB*Dbd50-Dbd48
        60: trans7*Dbd40-chordClarity*Dbd38-z59*Dbd30-z23*Dbd28+z11*Dbd20+z37*Dbd18-fluxBalance*Dbd10-z48*Dbd08+z22*Dbd00+z45*Dbcf8+z3*F9f60+trans3*Dbcf0+z32*Dbce8+z2*Dbce0+z9*Dbcd8+
        chordVariety*Dbcd0+decayB*Dbcc8+majorRatio*Dbcc0-z38*Dbcb8-z13*Dbcb0+deg0*Dbca8+peakCount*Dbca0-z27*Dbc98+deg5*Dbc90-z57*Dbc88+z39*Dbc80-lowMid*Dbc78-corrSame*Dbc70+z28*Dbc68-Dbc60
        61: t0=z18-Dba20;t1=t0*t0;t2=trans3-Dba78;t3=t2*t2;t4=z16-Db970;t5=t4*t4;t6=z18-Db988;t7=t6*t6;t8=z38-Db9a0;t9=t8*t8;t10=z23-Db9b8;t11=deg5-Db9c0;t12=t10*t10+t11*t11;t13=z6-Db9f0;
        t14=t13*t13;t15=z26-Dba20;t16=t15*t15;t17=z9-Dba38;t18=t17*t17;t19=z15-Dbac0;t20=t19*t19;t21=z63-Dba60;t22=t21*t21;t23=z40-Dba78;t24=t23*t23;t25=z41-Dba90;t26=t25*t25;t27=z46-
        Dbaa8;t28=t27*t27;t29=peakCount-Dbac0;t30=t29*t29;t31=tempoSpread-Dbad8;t32=trans9-Dbae0;t33=t31*t31+t32*t32;t34=trans3-Dbc40;t35=t34*t34;t36=z32-Dbc58;t37=t36*t36;t38=z2-Dbb50;
        t39=t38*t38;t40=z58-Dbb38;t41=t40*t40;t42=z20-Dbb20;t43=t42*t42;t44=z0-Dbb08;t45=t44*t44;t46=corrShift-Dbb50;t47=t46*t46;t48=trans2-Dba08;t49=t48*t48;t50=z61-Dba60;t51=t50*t50;
        t52=trans8-Dba08;t53=t52*t52;t54=z2-Db958;t55=t54*t54;pct(b4(t1,Db930)*Db928+(b4(t3,Db940)*Db938+(b4(t5,Db968)*Db960+(b4(t7,Db980)*Db978+(b4(t9,Db998)*Db990+(b4(t12,Db9b0)*Db9a8+
        (b4(t14,Dba48)*Db9e8+(b4(t16,Dba18)*Dba10+(b4(t18,Dba30)*Dba28+(b4(t20,Dba48)*Dba40+(b4(t22,Dba58)*Dba50+(b4(t24,Dba70)*Dba68+(b4(t26,Dba88)*Dba80+(b4(t28,Dbaa0)*Dba98+
        (b4(t30,Dbab8)*Dbab0+(b4(t33,Dbad0)*Dbac8+(b4(t35,Dbc38)*Dbc30+b4(t37,Dbc50)*Dbc48+(z24*Dbc28-(z8*Dbc20+z23*Dbc18)+z55*Dbc10-trans5*Dbc08-z30*Dbc00+z5*Dbbf8+z13*Dbbf0-
        corrSame*Dbbe8-trans2*Dbbe0+trans4*Dbbd8+trans1*Dbbd0+decayB*Dbbc8+z9*Dbbc0-z26*Dbbb8-z45*Dbbb0-z15*Dbba8-z54*Dbba0+peakSharp*Dbb98+deg5*Dbb90+z16*Dbb88-tempoSpread*Dbb80-
        z17*Dbb78+z22*Dbb70+keyClarity*Dbb68-z63*Dbb60)+z14*Dbb58-b4(t39,Dbb48)*Dbb40-b4(t41,Dbb30)*Dbb28-b4(t43,Dbb18)*Dbb10-b4(t45,Dbb00)*Dbaf8-b4(t47,Dbaf0)*Dbae8)))))))))-
        b4(t49,Dba00)*Db9f8)-b4(t51,Db9e0)*Db9d8-b4(t53,Db9d0)*Db9c8))))-b4(t55,Db950)*Db948))-Db920)
        62: pct(fluxBalance*Db640-z57*Db638+z43*Db630+majorRatio*Db628+z8*Db620-z31*Db618+z27*Db610+z50*Db608+lowMid*Db600+trans4*Db5f8-z36*Db5f0+z44*Db5e8-z34*Db5e0-corrSame*Db5d8+
        z25*Db5d0+z54*Db5c8+peakCount*Db5c0-z58*Db5b8+z15*Db5b0-deg0*Db5a8-z56*Db620-keyClarity*Db5a0+corrShift*Db598-deg1*Db590-z47*Db588-z32*Db758+z63*Db7f0-trans6*Db580+z30*Db578+
        peakHeight*Db570-z38*Db568-trans3*Db560+z23*Db558+trans8*Db550-trans2*Db548-z37*Db540-z53*Db538+z48*Db530-tempoSpread*Db528-z49*Db520+levelVar*Db518+z21*Db510-z29*Db508+z3*D9f68-
        z45*Db500-deg2*Db4f8-peakSharp*Db4f0+z33*Db4e8-trans7*Db4e0-z59*Db4d8-deg4*Db4d0-tempoReg*Db4c8-z55*Db4c0+z61*Db4b8+trans9*Db4b0+decayB*Db4a8+highMid*Db4a0-z17*Db498-z18*Db490+
        z46*Db488-z4*Db480-trans1*Db478+z5*Db470-z52*Db468-z28*Db460-z14*Db458-z22*Db450-z7*Db448-deg3*Db440+z0*Db438-z9*Db430-chordClarity*Db560-z41*Db428-z1*Db420-z11*Db418+(z19+
        z35)*D9f68+z13*Db410+z6*Db408-z10*Db400+z26*Db3f8+z12*Db3f0-z40*Db3e8+z39*Db3e0+z60*Db3d8+trans5*Db3d0-z24*Db3c8+z42*Db3c0+z20*Db3b8-trans0*Db3b0-deg5*Db3a8+z51*D9f68-z2*Db3a0+
        chordVariety*Db398-z16*Db390+valleyB*Db388+constB*D9f68+z62*Db380-Db378)
        63: t0=z3-Db370;t1=t0*t0;t2=z12-Db1e0;t3=t2*t2;t4=z45-Db248;t5=t4*t4;t6=z36-Dba60;t7=t6*t6;t8=deg4-Dbb08;t9=t8*t8;t10=z24-Db228;t11=trans2-Dbb08;t12=t10*t10+t11*t11;t13=z9-Db290;
        t14=z52-Dba38;t15=t13*t13+t14*t14+t1;t16=z53-Db9a0;t17=t16*t16;t18=z29-Dbb08;t19=t18*t18;t20=z61-Db9a0;t21=t20*t20;t22=z32-Db278;t23=trans9-Dbb38;t24=t22*t22+t23*t23;t25=z59-Db260;
        t26=t25*t25;t27=corrSame-Db240;t28=z50-Db248;t29=t27*t27+t28*t28;t30=z18-Dbb08;t31=z32-Db1d0;t32=t30*t30+t31*t31;pct(b4(t1,Db1b8)*D9f68+(b4(t3,Db9b0)*Db1d8+(b4(t5,Db1f0)*Db1e8+
        (b4(t7,Db200)*Db1f8+(b4(t9,Db210)*Db208+(b4(t12,Db220)*Db218+(b4(t15,Db288)*Db280+(z63*Db368-z6*Db360+z24*Db358-deg0*Db350-decayB*Db348-keyClarity*Db690-valleyB*Db340-z45*Db338+
        z34*Db330+z48*Db328+z10*Db320+z3*D9f68-peakCount*Db318+lowMid*Db310-z14*Db308+z38*Db300+trans1*Db2f8-z18*Db2f0-peakHeight*Db2e8-z12*Db2e0-z7*Db2d8+(z51+constB)*D9f68+
        majorRatio*Db2d0+z9*Db2c8-b4(t17,Db2c0)*Db2b8-b4(t19,Db2b0)*Db2a8-b4(t21,Db2a0)*Db298)-b4(t24,Db270)*Db268-b4(t26,Db258)*Db250-b4(t29,Db238)*Db230)))))-b4(t32,Db1c8)*Db1c0)+Db1b0)
        64: pct(z6*Dae18-z47*Dae10+z50*Dae08-z25*Dae00+levelVar*Dadf8-z4*Dadf0+keyClarity*Dade8-z11*Dade0-majorRatio*Dadd8-z33*Db798+z28*Dadd0+z58*Dadc8+z20*Dadc0+z44*Dadb8+z36*Dadb0-
        z0*Dada8-z16*Dada0-z34*Dad98+fluxBalance*Dad90+z23*Dad88+z40*Dad80+z15*Dad78+z10*Dad70-z12*Dad68-z48*Dad60+tempoSpread*Dad58+lowMid*Dad50-z22*Dad48-z43*Dad40+z55*Dad38-
        chordClarity*Dad30-z1*Dad28+deg5*Dad20-z32*Dad18+z59*Dad10+z56*Dad08+z38*Dad00+z49*Dacf8+z8*Dacf0-z13*Dace8+trans2*Dace0+z37*Dacd8+trans3*Dacd0-z61*Dacc8+z3*D9f68-trans6*Dacc0+
        z29*Dacb8+trans9*Dacb0+z21*Daca8-highMid*Daca0-decayB*Dac98-z24*Dac90-z31*Dac88+z41*Dac80+z39*Dac78-peakHeight*Dac70+trans1*Dac68-z62*Dac68-z5*Dac60+z46*Dac58-z42*Dac50+
        corrSame*Dac48+z57*Dac40-deg3*Dac38-z14*Dac30+z45*Dac28-peakCount*Dac20-peakSharp*Dac18-z63*Dac10+deg1*Dac08-z9*Dac00-z26*Dabf8-z60*Dabf0-trans4*Dabe8-z2*Db638-z17*Db000-
        corrShift*Dabe0+(z19+z35)*D9f68+deg2*Dabd8+deg0*Dabd0-valleyB*Dabc8-z53*Dabc0+tempoReg*Dabb8-trans0*Dabb0-trans7*Daba8-z7*Daba0-z27*Dab98+z52*Dab90-z18*Dab88+deg4*Dab80+z51*D9f68-
        trans5*Dab78+z54*Dad98+trans8*Dab70+z30*Dab68+constB*D9f68+chordVariety*Db7e0+Dab60)
        65: t0=highMid*Da8f0+tempoBpm*Da8e8+corrSame*Da8e0-trans1*Da8d8-keyClarity*Da8d0+trans0*Da8c8+valleyB*Da8c0-deg5*Da8b8-trans2*Db790-deg4*Da8b0-trans3*Db530+trans6*Da8a8-
        majorRatio*Da8a0+deg2*Da898-levelVar*Da890+deg0*Da888-peakCount*Da880-deg1*Da878-tempoReg*Da870-peakHeight*Da868-deg3*Da860-corrShift*Da858-chordClarity*Da850+trans9*Da848+
        decayB*Da840-peakSharp*Da838+fluxBalance*Da830-trans4*Db330+trans7*Da828-chordVariety*Da820+trans8*Da818+lowMid*Da810-trans5*Da808-tempoSpread*Da800+Da7f8;
        t1=if(decayB>Fdaf8,t0,if(peakSharp>Fc4b0,t0,if(peakSharp>Fdafc,t0,Fa7f4)));
        t2=if(tempoReg>Fc1b8,if(tempoReg>Fd278,t0,if(decayB>Fdaf8,t1,if(peakSharp>Fc4b0,t1,if(peakSharp>Fdafc,Fa7f4,t1)))),t0);
        t3=if(decayB>Fc268,t2,if(deg0>Fc170,Fa7f4,if(deg0>Fdbfc,t2,Fa7f4)));pct(if(tempoReg>Fd278,if(decayB>Fc268,if(decayB>Fd6f4,t3,if(peakHeight>Fd178,Fa7f4,t3)),t3),t2))
        66: t0=tempoReg-Db988;t1=t0*t0;t2=trans6-Dba08;t3=t2*t2;t4=deg1-Db9c0;t5=t4*t4;t6=peakCount-Da6e8;t7=t6*t6;t8=deg5-Db958;t9=t8*t8;t10=deg0-Dbaa8;t11=deg3-Dba20;t12=t10*t10+t11*t11;
        t13=keyClarity-Da7e0;t14=t13*t13;t15=deg3-Da7e0;t16=t15*t15;t17=trans6-Db9c0;t18=t17*t17;t19=levelVar-Db9f0;t20=t19*t19;t21=trans5-Da6d0;t22=t21*t21;t23=corrSame-Da6b8;t24=t23*t23;
        t25=deg1-Dbb08;t26=t25*t25;t27=b4(t1,Da670)*Da668+(b4(t3,Da680)*Da678+(b4(t5,Da6a0)*Da698+(b4(t7,Da6e0)*Da6d8+(b4(t9,Da6f8)*Da6f0+(b4(t12,Da708)*Da700+(b4(t14,Da7c8)*Da7c0+
        b4(t16,Da7d8)*Da7d0+(trans2*Da7b8+trans7*Da7b0-valleyB*Da7a8-trans8*Da7a0-corrShift*Da798+tempoReg*Da790+trans5*Da788+keyClarity*Da780+deg0*Da778-chordClarity*Da770+
        peakHeight*Da768+deg2*Da760-decayB*Da758-lowMid*Da750+tempoSpread*Da748+trans3*Da740+trans0*Da738-trans1*Da730)-b4(t18,Da728)*Da720-b4(t20,Da718)*Da710)))-b4(t22,Da6c8)*Da6c0-
        b4(t24,Da6b0)*Da6a8)-b4(t26,Da690)*Da688))+Da660;t28=if(peakSharp>Fc8f0,if(peakSharp>Fd5e8,t27,if(tempoReg>Fd338,if(tempoReg>Fdbfc,t27,if(trans9>Fd240,Fa7f4,t27)),t27)),t27);
        pct(if(peakSharp>Fd5e8,if(deg3>Fd6f0,if(deg2>Fdb00,t28,Fa7f4),t28),t28))
        67: t0=tempoSpread-Da5d0;t1=t0*t0;t2=deg0-Db228;t3=t2*t2;t4=trans2-Dbaa8;t5=t4*t4;t6=decayB-Db1d0;t7=deg2-Db278;t8=t6*t6+t7*t7;t9=peakHeight-Da5b8;t10=t9*t9;t11=b4(t1,Da5c8)*Da5c0+
        (b4(t3,Da5f0)*Da5e8+(lowMid*Da658+trans0*Da650+levelVar*Da648+deg2*Da640-tempoReg*Da638-trans1*Da630-trans6*Da628-highMid*Da620+peakSharp*Da618+trans8*Da610+decayB*Da608-
        b4(t5,Da600)*Da5f8)-b4(t8,Da5e0)*Da5d8)-b4(t10,Da5b0)*Da5a8+Da5a0;t12=if(keyClarity>Fd364,t11,if(deg3>Fd360,t11,if(trans0>Fd364,Fa7f4,t11)));
        t13=if(tempoReg>Fc940,if(tempoReg>Fc1b8,t11,if(keyClarity>Fd360,if(trans2>Fd6f4,t12,if(tempoSpread>Fdbfc,t12,if(deg0>Fd338,t12,Fa7f4))),t12)),t11);
        t14=if(tempoReg>Fc1b8,if(tempoReg>Fd600,t13,if(peakSharp>Fc39c,t13,Fa7f4)),t13);t15=if(peakCount>Fd364,if(peakCount>Fc8f0,t14,Fa7f4),t14);
        t16=if(peakCount>Fd278,t15,if(tempoSpread>Fd630,t15,if(trans3>Fd5d0,t15,if(tempoReg>Fd278,t15,Fa7f4))));
        t17=if(peakCount>Fd278,t16,if(tempoSpread>Fd630,t16,if(trans3>Fd5d0,t16,if(tempoReg>Fd278,Fa7f4,t16))));
        t18=if(peakCount>Fd278,t17,if(tempoSpread>Fd630,t17,if(trans3>Fc060,Fa7f4,t17)));
        t19=if(peakCount>Fd278,t18,if(tempoSpread>Fd630,if(tempoSpread>Fdbfc,t18,if(corrShift>Fc170,Fa7f4,t18)),t18));
        pct(if(tempoReg>Fd600,if(peakCount>Fc8f0,if(peakCount>Fd278,t19,if(tempoSpread>Fdbfc,Fa7f4,t19)),t15),t14))
        68: t0=deg4-Dbaa8;t1=t0*t0;t2=levelVar-Db278;t3=deg3-Da550;t4=t2*t2+t3*t3;t5=peakHeight-Dba60;t6=t5*t5;t7=b4(t1,Da598)*Da590+(decayB*Da588+trans3*Db668+trans6*Da580-tempoBpm*Da578-
        corrShift*Da570+lowMid*Db028-tempoReg*Da568+corrSame*Da560-fluxBalance*Da558)-b4(t4,Da548)*Da540-b4(t6,Da538)*Da530-Da528;
        t8=if(corrShift>Fc268,t7,if(trans4>Fd240,if(trans4>Fa524,t7,Fa7f4),t7));t9=if(corrShift>Fc268,if(corrShift>Fd338,t8,if(corrSame>Fd360,if(corrSame>Fd190,t8,Fa7f4),t8)),t8);
        t10=if(corrShift>Fd338,if(corrShift>Fdbfc,t9,if(peakHeight>Fdc00,if(peakHeight>Fc1b8,t9,if(fluxBalance>Fd190,t9,Fa7f4)),t9)),t9);
        t11=if(peakHeight>Fd6f0,if(peakCount>Fd190,t10,Fa7f4),t10);
        t12=if(corrShift>Fdbfc,if(corrShift>Fd240,t10,if(peakHeight>Fd6f0,if(peakCount>Fd6f0,if(peakCount>Fd278,t11,if(peakHeight>Fc908,Fa7f4,t11)),t11),t11)),t10);
        t13=if(deg1>Fdaf8,if(deg4>Fd364,t12,Fa7f4),t12);pct(if(corrShift>Fa520,if(peakHeight>Fd178,Fa7f4,if(peakHeight>Fd178,t12,if(deg1>Fdaf8,if(deg4>Fd360,Fa7f4,t13),t13))),t12))
        69: t0=deg2*Da518+tempoReg*Da510-trans3*Da508-decayB*Da500+peakSharp*Da4f8-trans5*Da4f0-trans2*Da4e8-tempoBpm*Da4e0+deg4*Da4d8+deg3*Da4d0+trans1*Da4c8+trans4*Da4c0+levelVar*Da4b8+
        peakHeight*Da4b0+chordVariety*Da4a8+trans0*Da4a0-trans6*Da498+trans7*Da490+deg1*Da488-deg5*Da480-valleyB*Da478+keyClarity*Da470+highMid*Da468-peakCount*Da460+majorRatio*Da458+
        corrSame*Da450-chordClarity*Da448+tempoSpread*Db3e8-lowMid*Da440-fluxBalance*Da438-trans8*Db8e8+trans9*Da430-deg0*Da428+corrShift*Da420-Da418;
        t1=if(corrShift>Fc268,t0,if(fluxBalance>Fdbfc,t0,Fa7f4));t2=if(corrShift>Fc4b0,t1,if(trans5>Fd364,t1,if(corrShift>Fdafc,Fa7f4,t1)));
        t3=if(corrShift>Fc268,if(corrShift>Fc4b0,t2,if(trans5>Fd240,if(trans5>Fa410,t2,Fa7f4),t2)),t1);
        pct(if(tempoReg>Fdbfc,t0,if(corrShift>Fdbfc,if(corrShift>Fc170,t3,if(highMid>Fc4b0,t3,Fa7f4)),t3)))
        70: t0=chordVariety*Da408-tempoSpread*Da400-peakHeight*Da3f8+trans6*Da3f0+peakCount*Da3e8-deg5*Da3e0+deg1*Da3d8-majorRatio*Dad20-levelVar*Da3d0-corrSame*Da3c8-trans8*Da3c0+
        trans4*Da3b8+trans7*Da3b0+trans2*Da3a8-deg3*Da3a0-tempoReg*Da398+lowMid*Da390+deg0*Da388+highMid*Da380+Da378;t1=if(corrSame>Fdbfc,if(corrSame>Fd210,t0,if(deg4>Fd600,Fa7f4,t0)),t0);
        t2=if(corrSame>Fd210,if(corrSame>Fc1b8,t1,if(trans2>Fc4b0,t1,if(decayB>Fdbfc,t1,Fa7f4))),t1);t3=if(majorRatio>Fd1b8,t2,if(deg4>Fc170,t2,Fa7f4));
        pct(if(trans4>Fdafc,t0,if(corrSame>Fc1b8,if(majorRatio>Fd1b8,if(majorRatio>Fc940,t3,Fa7f4),t3),t2)))
        71: t0=trans7*Da370-peakSharp*Da368-trans6*Da360+trans5*Da358-trans8*Da350+deg2*Da348-trans2*Da340+deg3*Da338+deg4*Dab58+trans4*Da330+trans0*Da328+deg5*Da320+chordVariety*Da318+
        highMid*Da310+trans1*Da308-decayB*Da300+keyClarity*Da2f8-peakHeight*Da4b8+tempoBpm*Dae98+corrSame*Da2f0-trans3*Da2e8-fluxBalance*Da2e0+majorRatio*Da2d8+deg1*Da2d0+tempoReg*Da2c8+
        trans9*Da2c0+tempoSpread*Da2b8+levelVar*Da2b0+valleyB*Da2a8+peakCount*Da2a0+deg0*Da298-corrShift*Da290+lowMid*Da288+chordClarity*Da280-Da278;
        t1=if(tempoReg>Fc39c,if(tempoReg>Fc940,t0,if(decayB>Fd210,t0,if(trans2>Fc940,if(chordVariety>Fc4b0,if(trans1>Fd5d0,Fa7f4,t0),t0),t0))),t0);
        pct(if(tempoReg>Fc940,if(tempoReg>Fa270,t1,if(trans4>Fd338,if(trans4>Fd1e8,t1,if(deg4>Fc060,if(tempoSpread>Fd630,if(tempoSpread>Fc060,t1,Fa7f4),t1),t1)),t1)),t1))
        72: t0=deg2*Da268-keyClarity*Da260-chordClarity*Da258+trans8*Da250-trans6*Da248-fluxBalance*Da240+tempoReg*Da238-trans3*Da230-highMid*Da228-corrShift*Da220+corrSame*Da218+
        deg0*Da210+tempoBpm*Dae80+trans2*Da208+trans0*Da200+decayB*Da1f8+deg5*Da1f0-Da1e8;t1=if(decayB>Fc268,t0,if(peakSharp>Fdafc,t0,Fa7f4));
        t2=if(decayB>Fc268,if(decayB>Fd6f4,t1,if(tempoReg>Fd278,if(trans3>Fd630,t1,Fa7f4),t1)),t1);
        pct(if(decayB>Fd6f4,if(decayB>Fd600,t2,if(peakHeight>Fc908,if(trunc(tempoBpm)<=123,t2,Fa7f4),t2)),t2))
        73: t0=deg3*Da1e0-tempoBpm*Da1d8+decayB*Da1d0+levelVar*Da1c8+deg4*Da1c0-majorRatio*Da1b8-trans7*Da1b0+tempoSpread*Da1a8-trans3*Da1a0+peakSharp*Da198+deg1*Da190-trans8*Da188-
        fluxBalance*Da180-deg5*Da178+deg0*Da170+tempoReg*Da168+corrShift*Da160+corrSame*Da158+peakCount*Da150+trans4*Da148-trans6*Da140+trans5*Da138+chordVariety*Da130-trans2*Da128+
        chordClarity*Da120+highMid*Da118+trans0*Db788+deg2*Da110-valleyB*Da108+peakHeight*Da100-trans9*Dadd0-trans1*Da0f8+lowMid*Da0f0+keyClarity*Da0e8-Da0e0;
        pct(if(peakHeight>Fd178,if(trans1>Fd338,t0,if(corrSame>Fdbfc,Fa7f4,t0)),t0))
        74: t0=chordVariety*Da0d8+trans1*Da0d0+trans2*Da0c8+tempoBpm*Daac8-deg1*Da0c0+peakCount*Da0b8-peakSharp*Da0b0-corrSame*Da0a8-valleyB*Da0a0-trans9*Da098-corrShift*Da090+deg5*Db0f8+
        trans3*Da088-deg2*Da080-chordClarity*Db090+deg0*Da968-fluxBalance*Da078-decayB*Da070+majorRatio*Da068+tempoSpread*Da060+trans5*Da058+highMid*Da050+lowMid*Da048-deg4*Da040-
        keyClarity*Da038-trans8*Dabc0-peakHeight*Da030-trans4*Da028-tempoReg*Da020+trans7*Da400-trans0*Da018+deg3*Da010+trans6*Da008-levelVar*Db100+Da000;
        t1=if(decayB>Fc268,t0,if(valleyB>Fc908,t0,if(trans5>Fd6f4,Fa7f4,t0)));pct(if(decayB>Fc358,if(tempoReg>Fd630,if(tempoReg>Fc39c,t1,if(chordClarity>Fc940,t1,Fa7f4)),t1),t1))
        """;

    static readonly string[] Lines = Split();
    static string[] Split()
    {
        var r = new List<string>();
        foreach (var l in Formulas.Split('\n')) { var c = l.IndexOf(':'); if (c > 0) r.Add(l[(c + 1)..].Trim()); else r[^1] += l.Trim(); }
        return [.. r];
    }

    /// <summary>Scores 25..74 in order.</summary>
    public static int[] Evaluate(ToneTables t, Dictionary<string, double> inputs)
    {
        var r = new int[Lines.Length];
        for (var i = 0; i < r.Length; i++) r[i] = new Parser(t, inputs).Run(Lines[i]);
        return r;
    }

    sealed class Parser(ToneTables t, Dictionary<string, double> inputs)
    {
        string _s = ""; int _p; readonly Dictionary<string, double> _local = [];

        public int Run(string line)
        {
            foreach (var part in line.Split(';'))
            {
                (_s, _p) = (part, 0); string? name = null;
                if (part[0] == 't' && part.IndexOf('=') is > 0 and < 4 and var eq) (name, _p) = (part[..eq], eq + 1);
                var v = Sum(); if (_p != _s.Length) throw new FormatException(part[_p..]);
                if (name == null) return Math.Abs(v) < int.MaxValue ? (int)v : int.MinValue; // an overflow counts as negative
                _local[name] = v;
            }
            throw new FormatException(line);
        }
        bool Take(char c) { if (_p >= _s.Length || _s[_p] != c) return false; _p++; return true; }
        void Need(char c) { if (!Take(c)) throw new FormatException(_s[_p..]); }
        double Sum() { var v = Product(); while (true) if (Take('+')) v += Product(); else if (Take('-')) v -= Product(); else return v; }
        double Product() { var v = Atom(); while (Take('*')) v *= Atom(); return v; }
        double Atom()
        {
            if (Take('(')) { var v = Sum(); Need(')'); return v; }
            var a = _p; while (_p < _s.Length && char.IsAsciiLetterOrDigit(_s[_p])) _p++;
            var w = _s[a.._p];
            if (w.Length == 5 && w[0] is 'D' or 'F') { var at = 0x30000 + int.Parse(w.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture); return w[0] == 'D' ? t.D(at) : t.F(at); }
            if (!Take('(')) return char.IsAsciiDigit(w[0]) ? int.Parse(w, CultureInfo.InvariantCulture) : _local.TryGetValue(w, out var x) ? x : inputs[w];
            if (w == "if")
            {
                double l = Sum(); bool c;
                if (Take('>')) c = l > Sum(); else { Need('<'); Need('='); c = l <= Sum(); }
                Need(','); var y = Sum(); Need(','); var n = Sum(); Need(')'); return c ? y : n;
            }
            double p = Sum(), q = Take(',') ? Sum() : 0, r = Take(',') ? Sum() : 0; Need(')');
            switch (w)
            {
                case "float": return (float)p;
                case "trunc": return (int)p;
                case "neg": return -p;
                case "exp": return Math.Exp(p);
                case "pow": return Math.Pow(p, q);
                case "p2": return p * p;
                case "sq": double d = (float)(p - q); return (float)(d * d + r);
                case "bell": return Math.Exp(-(p * p) * q);
                case "b4": return Math.Exp(p * p * q);
                case "pct": double h = t.F(0x3a7f0); return ((p - h) * t.F(0x3a7ec) + h) * t.F(0x3a7e8);
                default: throw new FormatException(w);
            }
        }
    }
}
