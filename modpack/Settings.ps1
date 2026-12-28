function Set-Options($name,$type,$values) {
    $file = "$config\Mod_$name.xml"
    if ([IO.File]::Exists($file)) { return }
    [IO.File]::WriteAllText($file, "<SettingsBlock><ModSettings Class=""$type"">$values</ModSettings></SettingsBlock>")
}
Set-Options '3357749890_ARYASC_ModMain_DrawMenu' 'ARY_AutomaticStumpChopping.ARYASC_Settings' '<ARYASC_enable_cut_blight>False</ARYASC_enable_cut_blight>'
Set-Options '2592535960_LPIMod' 'LetterPermanentInjury.LPISetting' '<alertColonist>True</alertColonist><alertPrisoner>True</alertPrisoner><alertPet>True</alertPet>'
Set-Options '2562730174_VisibleRaidPointsMod' 'VisibleRaidPoints.VisibleRaidPointsSettings' '<RaidEnemy>True</RaidEnemy><ShowInText>True</ShowInText>'
Set-Options '3563882422_BetterArchitectMod' 'BetterArchitect.BetterArchitectSettings' '<mysteryUnlocks>False</mysteryUnlocks>'
Set-Options '3515165298_AlmostThereMod' 'CaravanDontRest.AlmostThereSettings' '<RestThreshold>0.2</RestThreshold><ResumeThreshold>0.6</ResumeThreshold>'
Set-Options '1561769193_CommonSense' 'CommonSense.Settings' '<gui_manual_unload>False</gui_manual_unload><add_meal_ingredients>False</add_meal_ingredients>'
Set-Options '3245454244_AnimalsAreFunContinued' 'AnimalsAreFunContinued.Settings' '<AllowCrossFaction>False</AllowCrossFaction>'
Set-Options '1446523594_DubsMintMenusMod' 'DubsMintMenus.Settings' '<GearMenuActive>True</GearMenuActive><OverrideAssign>False</OverrideAssign><OverrideResearch>False</OverrideResearch><OverrideArchitect>False</OverrideArchitect><ReplacePlantMenu>True</ReplacePlantMenu>'
# v0.1.1 disabled the gear button. Migrate once so later preferences still stick.
$mint = "$config\Mod_1446523594_DubsMintMenusMod.xml"
$marker = "$config\.versus-mint-gear"
if (![IO.File]::Exists($marker)) {
    $settings = [xml][IO.File]::ReadAllText($mint)
    $node = $settings.SelectSingleNode('/SettingsBlock/ModSettings/GearMenuActive')
    if (!$node) {
        $node = $settings.SelectSingleNode('/SettingsBlock/ModSettings').AppendChild($settings.CreateElement('GearMenuActive'))
    }
    if ($node.InnerText -ne 'True') {
        $node.InnerText = 'True'
        $settings.Save($mint)
    }
    [IO.File]::WriteAllText($marker,'1')
}
$address = if ($HostAddress) { "<serverAddress>$HostAddress</serverAddress>" } else { '' }
Set-Options 'Versus_Multiplayer' 'Multiplayer.Client.MpSettings' "$address<serverSettings><direct>True</direct><lan>False</lan><syncConfigs>True</syncConfigs></serverSettings>"
