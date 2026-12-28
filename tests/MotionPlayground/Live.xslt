<!-- Derive clock-free controls at build time. Keep presenters, focus visuals, Track and Popup. -->
<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
 xmlns:w="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
 <xsl:template match="@*|node()">
  <xsl:copy><xsl:apply-templates select="@*|node()"/></xsl:copy>
 </xsl:template>
 <xsl:template match="w:EventTrigger|w:Trigger[w:Trigger.EnterActions]"/>
 <xsl:template match="w:Trigger[@Property='IsHighlighted']" priority="2">
  <w:Trigger Property="IsHighlighted" Value="True"><w:Setter TargetName="HoverSurface" Property="Opacity" Value="1"/></w:Trigger>
 </xsl:template>
 <xsl:template match="w:Grid[@x:Name='Root' and w:Border[@x:Name='BackgroundLayer'] and not(@Background)]">
  <xsl:copy><xsl:apply-templates select="@*"/><xsl:attribute name="Background">Transparent</xsl:attribute><xsl:apply-templates select="node()"/></xsl:copy>
 </xsl:template>
 <xsl:template match="w:Grid[w:Grid.RenderTransform/w:TranslateTransform[@x:Name='ThumbPosition']]">
  <xsl:copy><xsl:attribute name="x:Name">SwitchThumb</xsl:attribute><xsl:apply-templates select="@*|node()"/></xsl:copy>
 </xsl:template>
 <xsl:template match="w:Grid[@x:Name='PopupRoot']">
  <xsl:copy><xsl:apply-templates select="@*"/>
   <xsl:apply-templates select="w:Grid.RenderTransform"/>
   <w:Grid x:Name="PopupGlass" IsHitTestVisible="False" RenderTransformOrigin=".5,0">
    <xsl:apply-templates select="w:Border[not(w:Grid)]"/>
    <w:Border Background="{{DynamicResource Brush.PopupBase}}" CornerRadius="{{StaticResource Radius.M}}">
     <w:Grid><xsl:apply-templates select="w:Border/w:Grid/w:Border"/></w:Grid>
    </w:Border>
   </w:Grid>
   <w:Grid Background="Transparent"><xsl:apply-templates select="w:Border/w:Grid/w:ScrollViewer"/></w:Grid>
  </xsl:copy>
 </xsl:template>
</xsl:stylesheet>
